using System.ComponentModel;
using System.Text.Json;
using MeshCore.Windows.Core;
using NAudio.CoreAudioApi;

namespace MeshCore.Windows.Preview;

internal sealed class Js8PhyLab : UserControl
{
    private sealed record Input(string Id, string Label) { public override string ToString() => Label; }
    private static readonly int[] Modes = [0, 4, 1, 2, 8];
    private readonly string _executable;
    private readonly string? _clean;
    private readonly Func<Js8StationSettings, string, int, int, Action<string>, CancellationToken, Task>? _transmit;
    private Js8StationSettings? _station;
    private readonly ComboBox _engine = new()
    {
        Name = "hfLabEngine", DropDownStyle = ComboBoxStyle.DropDownList, Width = 205, AccessibleName = "HF Lab modem"
    };
    private readonly TextBox _target = new()
    {
        Width = 165, MaxLength = 15, PlaceholderText = "Callsign or @ALLCALL", AccessibleName = "Test message destination"
    };
    private readonly TextBox _message = new()
    {
        Width = 360, MaxLength = 180, PlaceholderText = "JS8 test message", AccessibleName = "Test message"
    };
    private readonly Button _send = new HfLinkTheme.ActionButton
    {
        Name = "hfLabTransmit", Text = "Transmit test…", AutoSize = true, Primary = true
    };
    internal bool IsTransmitting { get; private set; }
    internal event Action? TransmitStateChanged;
    private bool _txInhibited;
    private bool UseClean => _engine.SelectedIndex == 1;

    internal void SetTransmitInhibited(bool inhibited)
    {
        _txInhibited = inhibited;
        SetTxActions();
    }
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, AccessibleName = "Decode speed" };
    private readonly ComboBox _audio = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 245, AccessibleName = "Radio audio input" };
    private readonly NumericUpDown _offset = new() { Minimum = 100, Maximum = 3500, Value = 1500, Width = 75, AccessibleName = "Preferred audio offset in hertz" };
    private readonly Button _decode = new HfLinkTheme.ActionButton { Text = "Decode WAV…", AutoSize = true };
    private readonly Button _receive = new HfLinkTheme.ActionButton { Text = "Start receive", AutoSize = true };
    private readonly Label _level = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _status = new() { AutoSize = true };
    private readonly DataGridView _rows = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, RowHeadersVisible = false };
    private CancellationTokenSource? _stop;
    private Task? _operation;

    internal static string? Executable()
    {
        string? path = Environment.GetEnvironmentVariable("MCC_JS8_PHY");
        if (Path.IsPathFullyQualified(path ?? "") && File.Exists(path)) return path;
        return File.Exists(BundledPath) ? BundledPath : null;
    }

    private static string BundledPath => Path.Combine(AppContext.BaseDirectory, "js8-phy", "meshcore-js8-phy.exe");

    internal static string? CleanExecutable()
    {
        string? path = Environment.GetEnvironmentVariable("MCC_GFSK8_PHY");
        if (Path.IsPathFullyQualified(path ?? "") && File.Exists(path)) return path;
        string bundled = Path.Combine(AppContext.BaseDirectory, "js8-phy", "meshcore-gfsk8-phy.exe");
        return File.Exists(bundled) ? bundled : null;
    }

    internal Js8PhyLab(string executable, Js8StationSettings? station,
        Func<Js8StationSettings, string, int, int, Action<string>, CancellationToken, Task>? transmit)
    {
        _executable = executable;
        _clean = CleanExecutable();
        _transmit = transmit;
        _engine.Items.Add("JS8Call v3.0.3");
        if (_clean is not null) _engine.Items.Add("gfsk8-modem-clean");
        _engine.SelectedIndex = 0;
        Name = "hfLinkNativeReceiver";
        Dock = DockStyle.Fill;
        _mode.Items.AddRange(["Normal", "Slow", "Fast", "Turbo", "Ultra"]);
        _audio.Items.Add("Choose radio audio input");
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device) _audio.Items.Add(new Input(device.ID, device.FriendlyName));
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
        SetStation(station);
        ShowEngineStatus();
        _engine.SelectedIndexChanged += (_, _) => ShowEngineStatus();
        _send.Click += async (_, _) =>
        {
            if (IsTransmitting) await StopAsync();
            else await RunAsync(TransmitAsync, receiving: false, transmitting: true);
        };
        _audio.SelectedIndexChanged += (_, _) => _receive.Enabled = _audio.SelectedItem is Input;
        _receive.Click += async (_, _) =>
        {
            if (_operation is not null)
            {
                _receive.Enabled = false;
                await StopAsync();
            }
            else if (_audio.SelectedItem is Input input) await RunAsync(stop => ListenAsync(input, stop), receiving: true);
        };
        _decode.Click += async (_, _) =>
        {
            using var file = new OpenFileDialog { Filter = "WAV audio (*.wav)|*.wav", CheckFileExists = true };
            if (file.ShowDialog(this) == DialogResult.OK) await RunAsync(stop => DecodeAsync(file.FileName, stop), receiving: false);
        };
        foreach (string label in new[] { "Slot UTC", "From", "To", "Decoded text", "Offset (Hz)", "SNR (dB)" })
            _rows.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = label == "Decoded text" ? 250 : 80 });
        var controls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        controls.Controls.AddRange([_engine, _mode, _offset, new Label { Text = "Hz", AutoSize = true }, _audio, _decode, _receive, _level]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var txControls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        txControls.Controls.AddRange([_target, _message, _send]);
        layout.Controls.Add(controls, 0, 0);
        layout.Controls.Add(txControls, 0, 1);
        layout.Controls.Add(_status, 0, 2);
        layout.Controls.Add(_rows, 0, 3);
        Controls.Add(layout);
    }

    internal void SetStation(Js8StationSettings? station)
    {
        _station = station;
        SetTxActions();
        _audio.SelectedIndex = 0;
        foreach (Input input in _audio.Items.OfType<Input>().Where(input => input.Id == station?.Input))
            _audio.SelectedItem = input;
        _mode.SelectedIndex = Math.Max(0, Array.IndexOf(Modes, station?.Speed ?? 0));
        _offset.Value = station?.Offset ?? 1500;
        _receive.Enabled = _audio.SelectedItem is Input;
    }

    internal void SetDial(int hz)
    {
        if (_station is { } station) _station = station with { DialHz = hz };
    }

    internal void SetTxAudioAttenuation(int attenuation)
    {
        if (_station is { } station) _station = station with { TxAudioAttenuationDb = attenuation };
    }

    internal Task StopAsync()
    {
        _stop?.Cancel();
        return _operation ?? Task.CompletedTask;
    }

    private void ShowEngineStatus()
    {
        SetTxActions();
        ShowStatus(UseClean
            ? "gfsk8-modem-clean · Experimental. Test TX uses the station audio and VOX, RTS or DTR settings."
            : "JS8Call v3.0.3 · Native receive and WAV decoding.");
    }

    private void SetTxActions()
    {
        _target.Enabled = _message.Enabled = _operation is null && UseClean;
        _send.Enabled = IsTransmitting || !_txInhibited && _operation is null && UseClean && _transmit is not null &&
            Js8LabTransmitter.SupportsPtt(_station);
        _send.Text = IsTransmitting ? "Stop test TX" : "Transmit test…";
    }

    private async Task TransmitAsync(CancellationToken stop)
    {
        if (_clean is null || _station is not { } station || _transmit is null || !UseClean) return;
        string destination = _target.Text.Trim().ToUpperInvariant();
        string command = Js8CallClient.Compose(destination, _message.Text, publicMessage: destination == "@ALLCALL");
        int mode = Modes[_mode.SelectedIndex], offset = (int)_offset.Value;
        ShowStatus("Encoding test message…");
        var directory = Directory.CreateTempSubdirectory("mcc-lab-tx-");
        try
        {
            string wav = Path.Combine(directory.FullName, "tx.wav");
            int frames;
            await using (var modem = await Js8PhyClient.OpenAsync(_clean, stop, useClean: true))
                frames = await modem.EncodeMessageAsync(wav, mode, offset, station.Callsign, station.Grid, command, stop);
            stop.ThrowIfCancellationRequested();
            string prompt = $"Transmit {frames} JS8 frame(s) as {station.Callsign} on {station.DialHz / 1_000_000m:0.000000} MHz USB, {offset} Hz audio?\n\nConfirm the radio dial and clear frequency.\n\n{command}";
            if (MessageBox.Show(this, prompt, "HF Lab TX confirmation", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                ShowStatus("Test TX cancelled.");
                return;
            }
            await _transmit(station, wav, mode, frames, ShowStatus, stop);
            ShowStatus("Test TX finished.");
        }
        finally
        {
            File.Delete(Path.Combine(directory.FullName, "tx.wav"));
            directory.Delete();
        }
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation, bool receiving, bool transmitting = false)
    {
        if (_operation is not null) return;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _operation = completed.Task;
        IsTransmitting = transmitting;
        if (transmitting) TransmitStateChanged?.Invoke();
        SetTxActions();
        using var stop = new CancellationTokenSource();
        _stop = stop;
        _receive.Text = receiving ? "Stop receive" : "Start receive";
        _receive.Enabled = receiving;
        _decode.Enabled = _mode.Enabled = _offset.Enabled = _audio.Enabled = _engine.Enabled = false;
        if (!transmitting) _rows.Rows.Clear();
        try { await operation(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { ShowStatus(transmitting ? "Test TX stopped." : receiving ? "Receive stopped." : "Decode stopped."); }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or
            JsonException or Win32Exception or OperationCanceledException or TimeoutException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException)
        { ShowStatus(error.Message); }
        finally
        {
            _stop = null;
            _operation = null;
            IsTransmitting = false;
            if (transmitting) TransmitStateChanged?.Invoke();
            if (!IsDisposed)
            {
                _level.Text = "";
                _receive.Text = "Start receive";
                _decode.Enabled = _mode.Enabled = _offset.Enabled = _audio.Enabled = _engine.Enabled = true;
                SetTxActions();
                _receive.Enabled = _audio.SelectedItem is Input;
            }
            completed.SetResult();
        }
    }

    private Task ListenAsync(Input input, CancellationToken stop)
    {
        int mode = Modes[_mode.SelectedIndex], offset = (int)_offset.Value;
        var status = new Progress<string>(message => { if (!stop.IsCancellationRequested) ShowStatus(message); });
        var level = new Progress<double>(db => { if (!IsDisposed && !stop.IsCancellationRequested) _level.Text = $"Input {db:0} dBFS"; });
        var results = new Progress<Js8LiveResult>(result =>
        {
            if (IsDisposed || stop.IsCancellationRequested) return;
            AddRows(result.Frames, result.Start.ToString("HH:mm:ss"));
            ShowStatus($"Receiving · {result.Frames.Length} frame(s) at {result.Start:HH:mm:ss} UTC");
        });
        bool clean = UseClean;
        string executable = clean ? _clean! : _executable;
        var channel = _station is { } station && input.Id == station.Input ? station.ReceiveChannel : HfReceiveChannel.Mix;
        return Task.Run(() => Js8LiveReceiver.RunAsync(executable, input.Id, mode, offset, status, level, results, stop, clean, channel));
    }

    private async Task DecodeAsync(string path, CancellationToken stop)
    {
        ShowStatus("Decoding file…");
        await using var worker = await Js8PhyClient.OpenAsync(UseClean ? _clean! : _executable, stop, UseClean);
        var frames = await worker.DecodeWavAsync(path, Modes[_mode.SelectedIndex], (int)_offset.Value, stop);
        if (IsDisposed || stop.IsCancellationRequested) return;
        AddRows(frames, "");
        ShowStatus($"{frames.Length} decoded frame(s) · {_engine.SelectedItem}");
    }

    private void ShowStatus(string text) { if (!IsDisposed) _status.Text = text; }

    private void AddRows(IEnumerable<Js8PhyFrame> frames, string slot)
    {
        foreach (var frame in frames)
        {
            string text = string.IsNullOrEmpty(frame.Text) ? frame.Frame : frame.Text;
            if (frame.LowConfidence) text = $"[{text}]";
            int row = _rows.Rows.Add(slot, frame.From, frame.To, text, frame.OffsetHz.ToString("0.0"), frame.Snr);
            _rows.Rows[row].Cells[3].ToolTipText = $"Frame {frame.Frame} · timing {frame.TimeOffsetSeconds:0.000} s";
            if (_rows.Rows.Count > 500) _rows.Rows.RemoveAt(0);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _stop?.Cancel();
        base.Dispose(disposing);
    }
}
