using System.ComponentModel;
using System.Runtime.InteropServices;
using MeshCore.Windows.Core;
using NAudio.CoreAudioApi;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View
{
    private readonly Label _contactLink = new() { Name = "hfLinkContactHistory", Dock = DockStyle.Fill, AutoSize = true };
    private readonly Label _catReceive = new() { Name = "hfLinkCatReceive", AutoSize = true, Visible = false };
    private readonly Button _checkRadio;
    private Guid? _outgoingId;
    private string _outgoingProgress = "", _outgoingPiece = "";
    private bool _radioChecking;
    private (double Peak, long At)? _recentAudio;

    private void RefreshContactLink()
    {
        if (_settings.Station is not { } local || _contactRows.SelectedItem is not { } selected)
        {
            _contactLink.Text = "";
            return;
        }
        var station = selected.Station;
        try
        {
            var history = _store.Js8LinkHistory(local.Callsign, station.Callsign);
            string received = SnrText(selected.Snr ?? history.HeardSnr);
            string report = SnrText(history.ReportedSnr);
            if (history.ReportTime is { } time) report += $" ({time.ToLocalTime():g})";
            string speed = history.LastReceiptSpeed is 0 or 1 or 2 or 4 or 8
                ? HfJs8SettingsDialog.SpeedName(history.LastReceiptSpeed.Value) : "—";
            _contactLink.Text = $"{station.Callsign} · Heard {station.LastHeard.ToLocalTime():g}\n" +
                $"We heard them {received} · They reported {report}\n" +
                $"Last two-way {history.LastTwoWay?.ToLocalTime().ToString("g") ?? "—"} · Last receipt speed {speed}";
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { _contactLink.Text = "Link history unavailable."; }

        static string SnrText(int? snr) => snr is { } value ? $"{value:+0;-0;0} dB" : "—";
    }

    private void BeginOutgoing(Guid id)
    {
        _outgoingId = id;
        _outgoingPiece = "";
        SetOutgoingProgress("Preparing transmission");
        MarkRowsDirty(_inbox);
        if (_tabs.SelectedTab == _inbox) RefreshVisibleRows();
    }

    private void SetOutgoingProgress(string phase)
    {
        if (_outgoingId is null) return;
        _outgoingProgress = _outgoingPiece.Length == 0 ? phase : $"{_outgoingPiece} · {phase}";
        _inboxRows.InvalidateColumn(3);
    }

    private void EndOutgoing()
    {
        _outgoingId = null;
        _outgoingPiece = _outgoingProgress = "";
        _inboxRows.InvalidateColumn(3);
    }

    private void ReportTransmitPhase(Js8TransmitPhase phase)
    {
        if (IsDisposed || Disposing) return;
        switch (phase)
        {
            case Js8TransmitPhase.Waiting:
                _catReceive.Visible = false;
                SetOutgoingProgress("Waiting for TX slot");
                break;
            case Js8TransmitPhase.OnAir:
                SetOutgoingProgress("On air");
                break;
            case Js8TransmitPhase.CatReceive:
                _catReceive.Text = "Radio confirmed RX";
                _catReceive.Visible = true;
                break;
        }
    }

    private bool CanCheckRadio => _settings.Station is not null && !_radioChecking && !_sending &&
        !_haltInProgress && _nativeTx is null && _lab?.IsTransmitting != true &&
        (_nativeRx is null || _nativeRx.IsCompleted || NativeReady);

    private async Task CheckRadioAsync()
    {
        if (!CanCheckRadio || _settings.Station is not { } station) return;
        _radioChecking = true;
        SetActions();
        SetStatus("Checking radio setup…");
        string cat;
        try
        {
            cat = await Task.Run(() =>
            {
                if (station.CatRadio == Js8CatRadio.IcomIc7610)
                {
                    using var radio = new IcomIc7610(station);
                    return FormatDial(radio.ReadDialHz(), station.DialHz);
                }
                if (station.CatRadio == Js8CatRadio.Hamlib)
                {
                    using var radio = new HamlibRig(station);
                    return FormatDial(radio.ReadDialHz(), station.DialHz);
                }
                return "Manual tuning · no CAT dial readback";
            });
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException or
            UnauthorizedAccessException or Win32Exception or COMException)
        {
            cat = $"CAT read failed · {error.Message}";
        }
        if (IsDisposed || Disposing) { _radioChecking = false; return; }

        string audio = _recentAudio is { } sample && Environment.TickCount64 - sample.At <= 2000
            ? sample.Peak <= -75 ? "Audio · very low input"
                : $"Audio · {sample.Peak:0} dBFS peak{(sample.Peak >= -1 ? " (near clipping)" : "")}"
            : CheckInputEndpoint(station.Input);
        string decoder = !NativeReady ? "Decoder · stopped" :
            _receiveStatistics.LastDecode is { } decoded
                ? $"Decoder · last frame {decoded:HH:mm:ss} UTC" : "Decoder · listening for its first frame";
        using var result = new Form { Text = "HFLink radio check", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(490, 168) };
        var description = new Label { Dock = DockStyle.Fill, Padding = new Padding(14), Text = $"{cat}\n\n{audio}\n{decoder}" };
        var close = new HfLinkTheme.ActionButton { Text = "Close", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK };
        result.Controls.AddRange([description, close]);
        result.AcceptButton = result.CancelButton = close;
        HfLinkTheme.Apply(result);
        try { result.ShowDialog(this); }
        finally
        {
            _radioChecking = false;
            if (!IsDisposed && !Disposing)
            {
                SetStatus("Radio setup check finished.");
                SetActions();
            }
        }

        static string CheckInputEndpoint(string endpoint)
        {
            try
            {
                using var devices = new MMDeviceEnumerator();
                using var input = devices.GetDevice(endpoint);
                if (input.State != DeviceState.Active || input.DataFlow != DataFlow.Capture)
                    return "Audio · selected input is unavailable";
                float peak = input.AudioMeterInformation.MasterPeakValue;
                return peak > 0.0001f ? $"Audio · Windows input peak {20 * Math.Log10(peak):0} dBFS"
                    : "Audio · input available, no recent signal measured";
            }
            catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {
                return "Audio · selected input is unavailable";
            }
        }

        static string FormatDial(decimal actual, int expected) => actual == expected
            ? $"CAT dial · {actual / 1_000_000:0.000000} MHz"
            : $"CAT dial · {actual / 1_000_000:0.000000} MHz (HFLink expects {expected / 1_000_000m:0.000000} MHz)";
    }
}
