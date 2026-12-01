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
    private readonly Button _autoRxAudio;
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
    private List<double>? _rxCalibration;

    private bool CanAutoRx => _rxAudio.Enabled && NativeReady && _showWaterfall && !_leaving &&
        !_txHalted && !_sending && _nativeTx is null && _lab?.IsTransmitting != true;

    private Control CreateAudioControls()
    {
        RestoreTxAudioLevel();
        _txAudio.ValueChanged += (_, _) => SaveTxAudioLevel();
        _rxAudio.ValueChanged += (_, _) =>
        {
            if (_loadingAudioLevels) return;
            _rxCalibration = null;
            UpdateRxAudioLevel(write: true);
            SetAutoRxAction();
        };
        _audioControls.Controls.AddRange([_txAudioValue, _txAudio, _rxAudioValue, _rxAudio, _rxPeakValue, _rxPeakMeter, _autoRxAudio]);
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
        _rxCalibration?.Add(peak);
        _rxPeakMeter.Value = Math.Clamp((int)Math.Round(peak) + 60, 0, 60);
        long now = Environment.TickCount64;
        if (peak >= -1) _rxClipUntil = now + 2000;
        string level = peak < -60 ? "below −60" : $"{Math.Min(peak, 0):0}";
        _rxPeakValue.Text = now < _rxClipUntil ? $"RX peak {level} dBFS · near clip" : $"RX peak {level} dBFS";
    }

    private void SetAutoRxAction()
    {
        if (!CanAutoRx) _rxCalibration = null;
        _autoRxAudio.Enabled = CanAutoRx && _rxCalibration is null;
        _autoRxAudio.Text = _rxCalibration is null ? "Auto RX level" : "Measuring RX…";
    }

    private async Task AutoRxAudioAsync()
    {
        if (!CanAutoRx || _rxCalibration is not null || _settings.Station is not { } station) return;
        var peaks = new List<double>();
        _rxCalibration = peaks;
        SetAutoRxAction();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (IsDisposed || !ReferenceEquals(_rxCalibration, peaks) || !CanAutoRx) return;
            double peak = peaks.Count >= 10 ? peaks.Max() : double.NegativeInfinity;
            if (peak < -55)
            {
                SetStatus("RX audio is too quiet to measure. Check the input and run Auto RX again while receiving a signal.");
                return;
            }
            if (peak is >= -22 and <= -6)
            {
                SetStatus($"RX peak {peak:0} dBFS. Input level looks good.");
                return;
            }

            using var devices = new MMDeviceEnumerator();
            using var input = devices.GetDevice(station.Input);
            if (input.DataFlow != DataFlow.Capture || input.State != DeviceState.Active)
                throw new InvalidOperationException("The selected radio input is unavailable.");
            var volume = input.AudioEndpointVolume;
            var range = volume.VolumeRange;
            float oldLevel = volume.MasterVolumeLevel;
            float newLevel = Math.Clamp(oldLevel + (float)Math.Clamp(-12 - peak, -12, 6),
                range.MinDecibels, range.MaxDecibels);
            if (Math.Abs(newLevel - oldLevel) >= 0.1f) volume.MasterVolumeLevel = newLevel;
            float actualChange = volume.MasterVolumeLevel - oldLevel;
            ReadRxAudioLevel();
            if (Math.Abs(actualChange) < 0.1f)
            {
                SetStatus("Windows input gain is at its adjustment limit. Adjust the radio’s audio output and run Auto RX again.");
                return;
            }
            SetStatus($"Windows RX input gain changed by {actualChange:+0.0;-0.0} dB. Watch RX peak on the next signal.");
        }
        finally
        {
            if (ReferenceEquals(_rxCalibration, peaks)) _rxCalibration = null;
            if (!IsDisposed) SetAutoRxAction();
        }
    }
}
