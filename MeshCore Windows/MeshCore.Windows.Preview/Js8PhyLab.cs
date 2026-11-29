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

    internal Js8PhyLab(string executable, Js8StationSettings? station)
    {
        _executable = executable;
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
        _status.Text = "Native receive and WAV decoding. Standard JS8 messaging uses the managed modem.";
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
        controls.Controls.AddRange([_mode, _offset, new Label { Text = "Hz", AutoSize = true }, _audio, _decode, _receive, _level]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(controls, 0, 0);
        layout.Controls.Add(_status, 0, 1);
        layout.Controls.Add(_rows, 0, 2);
        Controls.Add(layout);
    }

    internal void SetStation(Js8StationSettings? station)
    {
        _audio.SelectedIndex = 0;
        foreach (Input input in _audio.Items.OfType<Input>().Where(input => input.Id == station?.Input))
            _audio.SelectedItem = input;
        _mode.SelectedIndex = Math.Max(0, Array.IndexOf(Modes, station?.Speed ?? 0));
        _offset.Value = station?.Offset ?? 1500;
        _receive.Enabled = _audio.SelectedItem is Input;
    }

    internal Task StopAsync()
    {
        _stop?.Cancel();
        return _operation ?? Task.CompletedTask;
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation, bool receiving)
    {
        if (_operation is not null) return;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _operation = completed.Task;
        using var stop = new CancellationTokenSource();
        _stop = stop;
        _receive.Text = receiving ? "Stop receive" : "Start receive";
        _receive.Enabled = receiving;
        _decode.Enabled = _mode.Enabled = _offset.Enabled = _audio.Enabled = false;
        _rows.Rows.Clear();
        try { await operation(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { ShowStatus(receiving ? "Receive stopped." : "Decode stopped."); }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or
            JsonException or Win32Exception or OperationCanceledException or System.Runtime.InteropServices.COMException)
        { ShowStatus(error.Message); }
        finally
        {
            _stop = null;
            _operation = null;
            if (!IsDisposed)
            {
                _level.Text = "";
                _receive.Text = "Start receive";
                _decode.Enabled = _mode.Enabled = _offset.Enabled = _audio.Enabled = true;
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
        return Task.Run(() => Js8LiveReceiver.RunAsync(_executable, input.Id, mode, offset, status, level, results, stop));
    }

    private async Task DecodeAsync(string path, CancellationToken stop)
    {
        ShowStatus("Decoding file…");
        await using var worker = await Js8PhyClient.OpenAsync(_executable, stop);
        var frames = await worker.DecodeWavAsync(path, Modes[_mode.SelectedIndex], (int)_offset.Value, stop);
        if (IsDisposed || stop.IsCancellationRequested) return;
        AddRows(frames, "");
        ShowStatus($"{frames.Length} decoded frame(s) · JS8Call v3.0.3 PHY");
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
