using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View
{
    private const int MaximumTxAttenuation = 45;
    private readonly TrackBar _txAudio = new()
    {
        Name = "hfLinkTxAudioLevel", AccessibleName = "TX audio level",
        Maximum = MaximumTxAttenuation, TickFrequency = 5, Width = 180, AutoSize = false, Height = 28
    };
    private readonly TrackBar _rxAudio = new()
    {
        Name = "hfLinkRxAudioLevel", AccessibleName = "Windows radio input level",
        Maximum = 100, TickFrequency = 10, LargeChange = 10, Width = 180, AutoSize = false, Height = 28,
        Enabled = false
    };
    private readonly Label _txAudioValue = new() { AutoSize = true };
    private readonly Label _rxAudioValue = new() { AutoSize = true, Text = "Radio input level" };
    private readonly Label _rxPeakValue = new() { AutoSize = true, Text = "RX peak —" };
    private readonly ProgressBar _rxPeakMeter = new()
    {
        AccessibleName = "Receive audio peak", Maximum = 60, Width = 180, Height = 9
    };
    private readonly FlowLayoutPanel _audioControls = new()
    {
        AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        Margin = Padding.Empty, Padding = new Padding(8, 0, 0, 0)
    };
    private bool _loadingAudioLevels;
    private long _rxClipUntil;

    private Control CreateAudioControls()
    {
        RestoreTxAudioLevel();
        _txAudio.ValueChanged += (_, _) => SaveTxAudioLevel();
        _rxAudio.ValueChanged += (_, _) => UpdateRxAudioLevel(write: true);
        _audioControls.Controls.AddRange([_txAudioValue, _txAudio, _rxAudioValue, _rxAudio, _rxPeakValue, _rxPeakMeter]);
        return _audioControls;
    }

    private void RestoreTxAudioLevel()
    {
        _loadingAudioLevels = true;
        _txAudio.Value = MaximumTxAttenuation - (_settings.Station?.TxAudioAttenuationDb ?? 0);
        _loadingAudioLevels = false;
        ShowTxAudioLevel();
    }

    private void ShowTxAudioLevel()
    {
        int attenuation = MaximumTxAttenuation - _txAudio.Value;
        _txAudioValue.Text = attenuation == 0 ? "TX audio · 0 dB (full)" : $"TX audio · −{attenuation} dB";
    }

    private void SaveTxAudioLevel()
    {
        if (_loadingAudioLevels || _settings.Station is not { } station) return;
        int attenuation = MaximumTxAttenuation - _txAudio.Value;
        var updated = _settings with { Station = station with { TxAudioAttenuationDb = attenuation } };
        try
        {
            _store.SaveJs8Settings(updated);
            _settings = updated;
            _lab?.SetTxAudioAttenuation(attenuation);
            ShowTxAudioLevel();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            RestoreTxAudioLevel();
            SetStatus($"TX audio level could not be saved. {error.Message}");
        }
    }

    private void ReadRxAudioLevel() => UpdateRxAudioLevel(write: false);

    private void UpdateRxAudioLevel(bool write)
    {
        if (_loadingAudioLevels) return;
        if (!_connectAllowed || _settings.Station is not { } station)
        {
            _rxAudio.Enabled = false;
            _rxAudioValue.Text = "Windows input level —";
            return;
        }
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var input = devices.GetDevice(station.Input);
            if (input.DataFlow != DataFlow.Capture || input.State != DeviceState.Active)
                throw new InvalidOperationException("The selected radio input is unavailable.");
            var volume = input.AudioEndpointVolume;
            if (write) volume.MasterVolumeLevelScalar = _rxAudio.Value / 100f;
            _loadingAudioLevels = true;
            _rxAudio.Value = Math.Clamp((int)Math.Round(volume.MasterVolumeLevelScalar * 100), 0, 100);
            _rxAudioValue.Text = $"Windows input level · {_rxAudio.Value}%";
            _rxAudio.Enabled = true;
        }
        catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            _rxAudio.Enabled = false;
            _rxAudioValue.Text = "Input level unavailable";
            if (write) SetStatus($"Windows could not set the radio input level. {error.Message}");
        }
        finally { _loadingAudioLevels = false; }
    }

    private void ShowRxPeak(double? db)
    {
        if (db is not { } peak)
        {
            _rxPeakMeter.Value = 0;
            _rxPeakValue.Text = "RX peak —";
            _rxClipUntil = 0;
            return;
        }
        _rxPeakMeter.Value = Math.Clamp((int)Math.Round(peak) + 60, 0, 60);
        long now = Environment.TickCount64;
        if (peak >= -1) _rxClipUntil = now + 2000;
        string level = peak < -60 ? "below −60" : $"{Math.Min(peak, 0):0}";
        _rxPeakValue.Text = now < _rxClipUntil ? $"RX peak {level} dBFS · near clip" : $"RX peak {level} dBFS";
    }
}
