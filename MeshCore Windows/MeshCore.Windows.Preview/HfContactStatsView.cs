using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed class HfContactStatsView : UserControl
{
    private sealed record Contact(string Callsign, string Country, string Grid, int Received, int Sent, int Confirmed, int HeartbeatReplies, DateTimeOffset Last);
    private sealed record CountryTotal(string Name, int Contacts);
    private readonly Dictionary<string, string> _countries = new(StringComparer.Ordinal);
    private readonly Label _contacts = Metric("hfStatsTwoWay"), _located = Metric("hfStatsCountries"),
        _confirmed = Metric("hfStatsConfirmed"), _heartbeatReplies = Metric("hfStatsHeartbeatReplies"), _heard = Metric("hfStatsHeard");
    private readonly HfVirtualGrid<Contact> _rows = new(contact => contact.Callsign,
        ("Callsign", contact => contact.Callsign), ("Country", contact => DisplayLocation(contact.Country)),
        ("Grid", contact => DisplayLocation(contact.Grid)), ("RX", contact => contact.Received),
        ("TX", contact => contact.Sent), ("ACKs", contact => contact.Confirmed),
        ("HB", contact => contact.HeartbeatReplies),
        ("Last exchange", contact => contact.Last.ToLocalTime().ToString("g"))) { Name = "hfLinkStatsContacts" };
    private readonly HfWorkedCountryMap _countryMap = new();
    private readonly HfVirtualGrid<CountryTotal> _countryRows = new(country => country.Name,
        ("Contacts", country => country.Contacts), ("Country / territory", country => country.Name)) { Name = "hfStatsCountryTotals" };
    private readonly Label _filterTitle = new() { Text = "All two-way contacts", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _clearCountry = new HfLinkTheme.ActionButton { Text = "Show all contacts", Name = "hfStatsClearCountry", AutoSize = true };
    private IReadOnlyList<Contact> _allContacts = [];
    private string? _selectedCountry;
    private readonly Label _empty = new() { Text = "No two-way contacts in saved HFLink activity yet.", AutoSize = true, Dock = DockStyle.Top };

    internal HfContactStatsView()
    {
        Dock = DockStyle.Fill;
        int[] widths = [76, 104, 60, 40, 40, 49, 40];
        for (int index = 0; index < widths.Length; index++) _rows.Columns[index].Width = widths[index];
        _rows.Columns[^1].MinimumWidth = 116;
        _rows.Columns[3].ToolTipText = "Received direct messages";
        _rows.Columns[4].ToolTipText = "Sent or submitted direct messages";
        _rows.Columns[5].ToolTipText = "ACK-confirmed direct messages";
        _rows.Columns[6].ToolTipText = "Heartbeat replies addressed to your callsign";
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var metrics = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        AddMetric(_contacts, "Two-way contacts");
        AddMetric(_located, "Countries / territories");
        AddMetric(_confirmed, "ACK-confirmed messages");
        AddMetric(_heartbeatReplies, "Heartbeat replies");
        AddMetric(_heard, "Stations heard");
        layout.Controls.Add(metrics, 0, 0);
        var results = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = new Padding(0, 12, 0, 0) };
        results.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        results.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));

        var contactList = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Margin = new Padding(0, 0, 12, 0) };
        contactList.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        contactList.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var contactHeader = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        contactHeader.Controls.AddRange([_filterTitle, _clearCountry]);
        _clearCountry.Visible = false;
        _clearCountry.Click += (_, _) => FilterByCountry(null);
        contactList.Controls.Add(contactHeader, 0, 0);
        var contactBody = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        contactBody.Controls.Add(_rows);
        contactBody.Controls.Add(_empty);
        contactList.Controls.Add(contactBody, 0, 1);
        results.Controls.Add(contactList, 0, 0);

        var countries = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Margin = Padding.Empty };
        countries.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        countries.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        countries.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        countries.Controls.Add(new Label { Text = "Select a country on the map or list", AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);
        countries.Controls.Add(_countryMap, 0, 1);
        _countryRows.Columns[0].Width = 78;
        _countryMap.CountrySelected += FilterByCountry;
        _countryRows.CellClick += (_, args) =>
        {
            if (_countryRows.ItemAt(args.RowIndex) is { } country) FilterByCountry(country.Name);
        };
        _countryRows.KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Enter || _countryRows.SelectedItem is not { } country) return;
            FilterByCountry(country.Name);
            args.Handled = args.SuppressKeyPress = true;
        };
        countries.Controls.Add(_countryRows, 0, 2);
        results.Controls.Add(countries, 1, 0);
        layout.Controls.Add(results, 0, 1);
        layout.Controls.Add(new Label { Text = "Based on saved direct messages and addressed heartbeat replies. Locations are estimated from reported grids.",
            AutoSize = true, Margin = new Padding(0, 7, 0, 0) }, 0, 2);
        Controls.Add(layout);

        void AddMetric(Label value, string title)
        {
            var card = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 2,
                Margin = new Padding(0, 0, 10, 2), Padding = new Padding(8, 2, 12, 3) };
            card.Controls.Add(new Label { Text = title, AutoSize = true }, 0, 0);
            card.Controls.Add(value, 0, 1);
            metrics.Controls.Add(card);
        }
    }

    internal void Refresh(string? callsign, IReadOnlyList<HfMessage> inbox, IReadOnlyList<HfHeardStation> heard,
        IReadOnlyList<Js8HeartbeatReply> heartbeatReplies)
    {
        var grids = heard.ToDictionary(station => station.Callsign, station => station.Grid, StringComparer.Ordinal);
        var contacts = new List<Contact>();
        var direct = inbox.Where(message => !message.Simulated && message.Format == HfMessageFormat.Js8Direct &&
            (message.Incoming ? message.To == callsign : message.From == callsign))
            .ToLookup(message => message.Incoming ? message.From : message.To, StringComparer.Ordinal);
        var replies = heartbeatReplies.ToLookup(reply => reply.Callsign, StringComparer.Ordinal);
        foreach (string peer in direct.Select(group => group.Key).Union(replies.Select(group => group.Key), StringComparer.Ordinal))
        {
            if (!Js8CallClient.TryCall(peer, out string call) || call == callsign) continue;
            var received = direct[peer].Where(message => message.Incoming).ToArray();
            var sent = direct[peer].Where(message => !message.Incoming &&
                message.Status is HfStatus.Submitted or HfStatus.Sent or HfStatus.Delivered).ToArray();
            int confirmed = sent.Count(message => message.Status == HfStatus.Delivered);
            int heartbeatCount = replies[peer].Count();
            if (heartbeatCount == 0 && confirmed == 0 && (received.Length == 0 || sent.Length == 0)) continue;
            string grid = grids.GetValueOrDefault(call, "");
            if (!_countries.TryGetValue(grid, out string? country))
                _countries[grid] = country = HfCountryLookup.ForGrid(grid);
            var last = received.Concat(sent).Select(message => message.Incoming ? message.Created : message.Delivered ?? message.Updated)
                .Concat(replies[peer].Select(reply => reply.Time)).Max();
            contacts.Add(new(call, country, grid, received.Length, sent.Length, confirmed, heartbeatCount, last));
        }

        _contacts.Text = contacts.Count.ToString();
        var worked = contacts.Where(contact => contact.Country.Length != 0).GroupBy(contact => contact.Country, StringComparer.Ordinal)
            .Select(group => new CountryTotal(group.Key, group.Count())).OrderByDescending(country => country.Contacts)
            .ThenBy(country => country.Name).ToArray();
        _located.Text = worked.Length.ToString();
        _countryMap.SetCountries(worked.Select(country => country.Name));
        _countryRows.SetItems(worked);
        _confirmed.Text = contacts.Sum(contact => contact.Confirmed).ToString();
        _heartbeatReplies.Text = contacts.Sum(contact => contact.HeartbeatReplies).ToString();
        _heard.Text = heard.Count.ToString();
        _allContacts = contacts.OrderByDescending(contact => contact.Last).ThenBy(contact => contact.Callsign).ToArray();
        FilterByCountry(worked.Any(country => country.Name == _selectedCountry) ? _selectedCountry : null);
    }

    private void FilterByCountry(string? country)
    {
        _selectedCountry = country;
        _countryMap.SetSelection(country);
        if (country is not null) _countryRows.SelectItem(country);
        else _countryRows.ClearSelection();

        var shown = country is null ? _allContacts : _allContacts.Where(contact => contact.Country == country).ToArray();
        _rows.SetItems(shown);
        _empty.Visible = shown.Count == 0;
        _rows.Visible = shown.Count > 0;
        _filterTitle.Text = country is null ? "All two-way contacts" : $"{country} ({shown.Count})";
        _clearCountry.Visible = country is not null;
    }

    private static Label Metric(string name) => new() { Name = name, Text = "0", AutoSize = true, Font = new Font("Segoe UI", 17, FontStyle.Bold) };
    private static string DisplayLocation(string value) => value.Length == 0 ? "Unknown" : value;
}
