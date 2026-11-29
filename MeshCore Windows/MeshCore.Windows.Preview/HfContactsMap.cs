using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed class HfContactsMap(Uri address, CoreWebView2Environment environment) : UserControl
{
    private sealed record Point(string Callsign, string Grid, double Latitude, double Longitude);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly WebView2 _map = new() { Dock = DockStyle.Fill, Name = "hfLinkContactsMap" };
    private readonly Label _error = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false };
    private Point[] _points = [];
    private int _total;
    private string? _focused;
    private bool _initialized, _ready;

    internal async Task LoadAsync()
    {
        if (_initialized || IsDisposed) return;
        _initialized = true;
        Dock = DockStyle.Fill;
        Controls.Add(_map);
        Controls.Add(_error);
        HfLinkTheme.Apply(this);
        try
        {
            await _map.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;
            var core = _map.CoreWebView2;
            core.Settings.UserAgent += $" MeshCore-Command-HFLink/{typeof(HfContactsMap).Assembly.GetName().Version?.ToString(3)}";
            core.NavigationStarting += (_, args) =>
            {
                args.Cancel = args.Uri != address.AbsoluteUri;
                if (!args.Cancel) _ready = false;
            };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess) ShowError("Could not load the HFLink contact map.");
            };
            core.WebMessageReceived += (_, args) =>
            {
                if (args.Source != address.AbsoluteUri || args.WebMessageAsJson != "\"ready\"") return;
                _ready = true;
                _error.Hide();
                SendContacts();
                if (_focused is not null) FocusContact(_focused);
            };
            _map.Source = address;
        }
        catch (Exception error) when (error is InvalidOperationException or COMException)
        {
            if (!IsDisposed) ShowError(error.Message);
        }
    }

    internal void SetContacts(IReadOnlyList<HfHeardStation> contacts)
    {
        var points = contacts.Select(contact => (Contact: contact, Center: Maidenhead.Center(contact.Grid)))
            .Where(entry => entry.Center.HasValue)
            .OrderBy(entry => entry.Contact.Callsign, StringComparer.Ordinal)
            .Select(entry => new Point(entry.Contact.Callsign, entry.Contact.Grid, entry.Center!.Value.Latitude, entry.Center.Value.Longitude))
            .ToArray();
        if (_total == contacts.Count && _points.SequenceEqual(points)) return;
        _total = contacts.Count;
        _points = points;
        if (_ready) SendContacts();
    }

    internal void FocusContact(string? callsign)
    {
        _focused = callsign;
        if (_ready) Send(new { type = "focus", callsign });
    }

    private void SendContacts() => Send(new { type = "contacts", points = _points, total = _total });

    private void Send<T>(T value)
    {
        if (IsDisposed || _map.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(value, Json)); }
        catch (Exception error) when (error is InvalidOperationException or COMException)
        { ShowError("The HFLink contact map connection was interrupted."); }
    }

    private void ShowError(string message)
    {
        _ready = false;
        _error.Text = message;
        _error.Show();
    }
}
