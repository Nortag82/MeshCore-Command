using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

/// <summary>Development-only firmware dialog. Hardware qualification is still required.</summary>
internal sealed class FirmwareDialog : Form
{
    private sealed record Choice(string Label, string Id) { public override string ToString() => Label; }
    private readonly ComboBox _board = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 310 };
    private readonly ComboBox _port = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    private readonly TextBox _ssid = new() { Width = 310 };
    private readonly TextBox _password = new() { Width = 310, UseSystemPasswordChar = true };
    private readonly Label _wifiLabel = new() { Text = "Wi-Fi network (2.4 GHz)", AutoSize = true };
    private readonly Label _passwordLabel = new() { Text = "Wi-Fi password", AutoSize = true };
    private readonly Label _portLabel = new() { Text = "USB serial port", AutoSize = true };
    private readonly FlowLayoutPanel _ports = new() { AutoSize = true };
    private readonly Button _flash = new() { Text = "Flash and configure", AutoSize = true };
    private readonly Button _refresh = new() { Text = "Refresh ports", AutoSize = true };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Width = 310 };
    private readonly Label _status = new() { Text = "Experimental: use a dedicated test board.", AutoSize = true, MaximumSize = new Size(420, 0) };
    private readonly Label _guide = new() { AutoSize = true, MaximumSize = new Size(410, 0), Margin = new Padding(0, 8, 0, 8) };
    private readonly Func<string, bool> _portInUse;
    private bool _busy;
    public bool IsBusy => _busy;

    public FirmwareDialog(Func<string, bool> portInUse)
    {
        _portInUse = portInUse; Text = "Firmware — development preview"; Width = 480; Height = 560;
        StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        var choices = new[] { new Choice("Heltec V3 — no screen", "v3-headless"), new Choice("Heltec V3 — OLED", "v3-oled"),
            new Choice("Heltec V4 — automatic display", "v4-auto"), new Choice("Heltec V4 — TFT", "v4-tft"),
            new Choice("Heltec V4 R8 — no screen", "r8-headless"), new Choice("Heltec V4 R8 — OLED", "r8-oled"),
            new Choice("Wireless Tracker V2 — no screen", "tracker-headless"), new Choice("Wireless Tracker V2 — screen", "tracker-screen"),
            new Choice("T-Beam S3 Supreme SX1262", "tbeam-oled"),
            new Choice("Heltec V3 — BLE & motion detector", "v3-detector"),
            new Choice("Heltec T114 — BLE & motion detector (UF2)", "t114-detector") };
        _board.Items.AddRange(choices); _board.SelectedIndex = 0;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(18), AutoScroll = true };
        layout.Controls.Add(new Label { Text = "Board and display", AutoSize = true }); layout.Controls.Add(_board);
        layout.Controls.Add(_guide);
        layout.Controls.Add(_portLabel);
        _ports.Controls.Add(_port); _ports.Controls.Add(_refresh); layout.Controls.Add(_ports);
        layout.Controls.Add(_wifiLabel); layout.Controls.Add(_ssid);
        layout.Controls.Add(_passwordLabel); layout.Controls.Add(_password);
        layout.Controls.Add(_progress); layout.Controls.Add(_status); layout.Controls.Add(_flash); Controls.Add(layout);
        _board.SelectedIndexChanged += (_, _) => UpdateGuide();
        _refresh.Click += (_, _) => RefreshPorts(); _flash.Click += async (_, _) => await FlashAsync();
        FormClosing += (_, e) => { if (_busy) { e.Cancel = true; _status.Text = "Wait until the firmware operation finishes."; } };
        UpdateGuide(); RefreshPorts();
    }

    private void UpdateGuide()
    {
        if (_board.SelectedItem is not Choice choice) { _guide.Text = ""; return; }
        bool uf2 = choice.Id == "t114-detector", detector = uf2 || choice.Id == "v3-detector";
        _ssid.Visible = _password.Visible = _wifiLabel.Visible = _passwordLabel.Visible = !detector;
        _portLabel.Visible = _ports.Visible = !uf2;
        _flash.Text = uf2 ? "Save T114 UF2…" : detector ? "Flash detector" : "Flash and configure";
        if (uf2) {
            _guide.Text = "Save the T114 image, then double-press RESET and copy it to the HT-n5262 bootloader drive. After it restarts, connect to it as a USB radio.";
            return;
        }
        if (detector) {
            _guide.Text = "Connect the V3 antenna and a USB data cable. After flashing, add it as a USB radio and open Radio → BLE & motion detector.";
            return;
        }
        string recovery = choice.Id switch {
            var id when id.StartsWith("v3-", StringComparison.Ordinal) => "If the port is missing, check the CP210x driver in Device Manager. If flashing cannot connect, try holding PRG as flashing starts.",
            var id when id.StartsWith("v4-", StringComparison.Ordinal) || id.StartsWith("r8-", StringComparison.Ordinal) => "If the port is missing, hold PRG while connecting USB, release it, then refresh the ports.",
            var id when id.StartsWith("tracker-", StringComparison.Ordinal) => "If the port is missing, hold USER while connecting USB, release it, then refresh the ports.",
            _ => "If the port is missing, check the cable and Device Manager. If the board has a BOOT button, hold it while connecting USB, then release and refresh."
        };
        _guide.Text = "Connect an antenna and a USB data cable, then close other apps using the port. " + recovery +
            " The board resets automatically during setup; keep USB connected until Wi-Fi setup finishes. If the port changes, refresh and select it again.";
    }

    private void RefreshPorts()
    {
        string? previous = _port.SelectedItem as string; _port.Items.Clear(); _port.Items.AddRange(UsbGps.Ports());
        if (previous is not null && _port.Items.Contains(previous)) _port.SelectedItem = previous; else if (_port.Items.Count > 0) _port.SelectedIndex = 0;
    }

    private async Task FlashAsync()
    {
        if (_busy) return;
        string password = _password.Text;
        try
        {
            if (_board.SelectedItem is not Choice choice) throw new ArgumentException("Choose the exact board.");
            string firmware = Path.Combine(AppContext.BaseDirectory, "firmware"), tool = Path.Combine(AppContext.BaseDirectory, "espflash.exe");
            if (choice.Id == "t114-detector") {
                byte[] image = FirmwareCatalog.ReadDetectorUf2(firmware);
                using var save = new SaveFileDialog { FileName = "MeshCore-T114-Detector.uf2", Filter = "T114 UF2 firmware|*.uf2", DefaultExt = "uf2" };
                if (save.ShowDialog(this) == DialogResult.OK) {
                    await File.WriteAllBytesAsync(save.FileName,image);
                    _status.Text = "T114 image saved. Copy it to the HT-n5262 bootloader drive.";
                    _progress.Value = 100;
                }
                return;
            }
            if (_port.SelectedItem is not string port) throw new ArgumentException("Choose the USB port.");
            bool detector = choice.Id == "v3-detector";
            if (!detector) FirmwareCatalog.ValidateWifiCredentials(_ssid.Text, password);
            if (_portInUse(port)) throw new InvalidOperationException("Disconnect this USB radio in the preview before flashing it.");
            _ = FirmwareCatalog.Verify(firmware, choice.Id);
            if (!File.Exists(tool)) throw new FileNotFoundException("The verified native flasher is not installed. Run Fetch-EspFlash.ps1 before building.");
            if (MessageBox.Show(this, "Flash the selected test board? Its firmware and partition layout will be replaced, and its identity or settings may not carry over.", "Confirm test flash", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _busy = true; _flash.Enabled = false; _refresh.Enabled = false; _board.Enabled = false; _port.Enabled = false;
            var updates = new Progress<FlashProgress>(item => { _progress.Value = Math.Clamp(item.Percent, 0, 100); _status.Text = item.Message; });
            await new EspFlashExecutor(new EspFlashTool(tool)).FlashAsync(firmware, choice.Id, port, UsbGps.Ports(), updates);
            if (detector) {
                _status.Text = "Detector flashed. Connect as a USB radio to configure the recipient and alert routing.";
                _progress.Value = 100;
                return;
            }
            _status.Text = "Firmware verified. Configuring Wi-Fi…";
            await Task.Delay(1000);
            var address = await UsbWifiProvisioner.ConfigureAsync(port, _ssid.Text, password);
            _status.Text = "Wi-Fi configured. Radio address: " + address; _progress.Value = 100;
        }
        catch (Exception error) { _status.Text = error.Message; }
        finally { _password.Clear(); _busy = false; _flash.Enabled = true; _refresh.Enabled = true; _board.Enabled = true; _port.Enabled = true; }
    }
}
