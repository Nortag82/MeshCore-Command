using System.IO.Ports;
using NAudio.CoreAudioApi;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed class HfJs8SettingsDialog : Form
{
    private sealed record Device(string Id, string Name) { public override string ToString() => Name; }
    private sealed record Speed(int Value, string Name) { public override string ToString() => Name; }
    internal sealed record BandPreset(string Band, decimal Mhz)
    {
        internal int Hz => (int)(Mhz * 1_000_000m);
        public override string ToString() => $"{Band}  ·  {Mhz:0.000#} MHz";
    }

    // JS8Call 3.0.3 defaults within HFLink's supported dial range.
    private static readonly BandPreset[] Bands =
    [
        new("160 m", 1.8435m), new("80 m", 3.578m), new("60 m", 5.363m), new("40 m", 7.078m),
        new("30 m", 10.130m), new("20 m", 14.078m), new("17 m", 18.104m), new("15 m", 21.078m),
        new("12 m", 24.922m), new("10 m", 28.078m), new("6 m", 50.318m)
    ];
    internal static IReadOnlyList<BandPreset> BandPresets => Bands;
    private static readonly Speed[] Speeds = [new(0, "Normal"), new(4, "Slow"), new(1, "Fast"), new(2, "Turbo"), new(8, "Ultra")];
    internal static string SpeedName(int speed) => Speeds.Single(item => item.Value == speed).Name;
    internal Js8LinkSettings Settings { get; private set; }
    internal bool ReplyToCq { get; private set; }

    internal HfJs8SettingsDialog(Js8LinkSettings settings, Action<IWin32Window>? openArchive = null, bool replyToCq = false)
    {
        Settings = settings;
        var station = settings.Station;
        Text = "HFLink settings";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(780, 800);
        var layout = new TableLayoutPanel
        {
            Name = "hfLinkSettingsFields", Dock = DockStyle.Fill, Padding = new Padding(22, 14, 22, 8),
            ColumnCount = 2, AutoScroll = true
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var call = new TextBox { Text = station?.Callsign ?? "", MaxLength = 15 };
        var grid = new TextBox { Text = station?.Grid ?? "", MaxLength = 6 };
        var input = AudioDevices(DataFlow.Capture, station?.Input);
        var receiveChannel = Choices(["Mix to mono", "Left", "Right"]);
        receiveChannel.SelectedIndex = (int)(station?.ReceiveChannel ?? HfReceiveChannel.Mix);
        var output = AudioDevices(DataFlow.Render, station?.Output);
        var ptt = Choices(["VOX", "RTS", "DTR", "CAT"]);
        var models = HamlibRig.Models();
        var rig = Choices(["Manual tuning", "Yaesu FT-450 (legacy)", "Icom IC-7610 (CI-V)", .. models]);
        rig.Name = "hfLinkCatRadio";
        rig.AutoCompleteSource = AutoCompleteSource.ListItems;
        rig.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        rig.SelectedItem = models.FirstOrDefault(model => model.Id == station?.HamlibModel);
        if (station is { CatRadio: Js8CatRadio.Hamlib } && rig.SelectedItem is null)
        {
            rig.Items.Add(new HamlibRig.Model(station.HamlibModel, $"Hamlib model {station.HamlibModel} (unavailable)"));
            rig.SelectedIndex = rig.Items.Count - 1;
        }
        else if (station?.CatRadio != Js8CatRadio.Hamlib)
        {
            if (station?.CatRadio == Js8CatRadio.IcomIc7610) rig.SelectedIndex = 2;
            else if (string.IsNullOrEmpty(station?.CatPort)) rig.SelectedIndex = 0;
            else if (models.FirstOrDefault(model => model.Id == HamlibRig.YaesuFt450Model) is { } ft450) rig.SelectedItem = ft450;
            else rig.SelectedIndex = 1;
        }
        ptt.SelectedItem = station?.Ptt;
        var serial = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Text = station?.SerialPort ?? "" };
        serial.Items.AddRange(SerialPort.GetPortNames().Order().Cast<object>().ToArray());
        serial.Enabled = ptt.SelectedItem is "RTS" or "DTR";
        ptt.SelectedIndexChanged += (_, _) => serial.Enabled = ptt.SelectedItem is "RTS" or "DTR";
        var cat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Text = station?.CatPort ?? "" };
        cat.Items.AddRange(serial.Items.Cast<object>().ToArray());
        var baud = Choices([]);
        var noCatFlowControl = new CheckBox
        {
            Name = "hfLinkDisableCatFlowControl", Text = "Disable RTS/CTS handshaking",
            Checked = station?.DisableCatFlowControl == true, AutoSize = true
        };
        const string modelBaud = "Radio default";
        var address = new NumericUpDown { Hexadecimal = true, Minimum = 1, Maximum = 0xEF, Value = station?.CiVAddress ?? 0x98 };
        void UpdateCatControls()
        {
            bool icom = rig.SelectedIndex == 2, hamlib = rig.SelectedItem is HamlibRig.Model;
            cat.Enabled = baud.Enabled = rig.SelectedIndex != 0;
            noCatFlowControl.Enabled = hamlib;
            address.Enabled = icom;
            object previousBaud = baud.SelectedItem ?? (station?.CatRadio == Js8CatRadio.Hamlib && station.CatBaud == 0
                ? modelBaud : station?.CatBaud ?? 4800);
            baud.Items.Clear();
            baud.Items.AddRange(hamlib ? [modelBaud, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400]
                : icom ? [4800, 9600, 19200, 38400, 115200] : [4800, 9600, 19200, 38400]);
            baud.SelectedItem = baud.Items.Contains(previousBaud) ? previousBaud : 19200;
        }
        UpdateCatControls();
        rig.SelectedIndexChanged += (_, _) =>
        {
            UpdateCatControls();
            if (rig.SelectedItem is HamlibRig.Model) baud.SelectedItem = modelBaud;
        };
        var dial = DialInput(station?.DialHz ?? 14_078_000);
        dial.Name = "hfLinkSettingsDial";
        var band = Choices(["Custom frequency", .. Bands]);
        band.Name = "hfLinkBandPreset";
        void MatchBand()
        {
            int index = Array.FindIndex(Bands, preset => preset.Mhz == dial.Value);
            band.SelectedIndex = index + 1;
        }
        MatchBand();
        band.SelectedIndexChanged += (_, _) =>
        {
            if (band.SelectedItem is BandPreset preset) dial.Value = preset.Mhz;
        };
        dial.ValueChanged += (_, _) => MatchBand();
        var delay = new NumericUpDown { Minimum = .1m, Maximum = 2, Value = station?.TxDelay ?? .2m, DecimalPlaces = 2, Increment = .05m };
        var speed = Choices(Speeds);
        speed.SelectedItem = Speeds.Single(item => item.Value == (station?.Speed ?? 0));
        var offset = new NumericUpDown { Minimum = 100, Maximum = 3500, Value = station?.Offset ?? 1500, Increment = 10 };

        var group = new TextBox { Text = settings.PublicGroup, MaxLength = 9 };
        var relay = new TextBox { Text = settings.Relay, MaxLength = 15 };
        var auto = new CheckBox { Text = "Allow HFLink to acknowledge incoming messages", AutoSize = true, Checked = station?.AutoReply ?? false };
        var cq = new CheckBox { Name = "hfLinkReplyToCq", Text = "Automatically answer @ALLCALL CQ on this band", AutoSize = true, Checked = replyToCq };
        dial.ValueChanged += (_, _) => cq.Checked = false;
        var info = new TextBox { Name = "hfLinkStationInfo", Text = station?.Info ?? "", MaxLength = Js8StationSettings.InfoLimit,
            PlaceholderText = "Example: FT-450 DIPOLE" };
        var multiDecode = new CheckBox { Text = "Decode all JS8 speeds (MULTI)", Name = "hfLinkMultiDecode", AutoSize = true,
            Checked = station?.MultiDecode ?? false };
        var autoSpeed = new CheckBox { Text = "Try Fast for confirmed Command messages in Normal mode", AutoSize = true,
            Checked = station?.AutoCommandSpeed ?? false };
        var retry = new CheckBox { Text = "Retry unacknowledged direct messages on recipient heartbeat", AutoSize = true,
            Checked = settings.RetryOnHeartbeat };
        var repeatText = new TextBox { Text = settings.BroadcastSchedule?.Text ?? "", MaxLength = 180 };
        var repeatMinutes = new NumericUpDown { Minimum = 1, Maximum = 360, Value = settings.BroadcastSchedule?.Minutes ?? 15 };
        var heartbeatMinutes = new NumericUpDown { Minimum = 1, Maximum = 360, Value = settings.HeartbeatMinutes };
        foreach (var (caption, control) in new (string, Control)[]
        {
            ("Station callsign", call), ("Maidenhead locator", grid), ("Radio audio input", input),
            ("Receive audio channel", receiveChannel), ("Radio audio output", output),
            ("PTT method", ptt), ("PTT COM port", serial), ("CAT radio", rig), ("CAT COM port", cat),
            ("CAT baud rate", baud), ("CAT flow control", noCatFlowControl), ("Icom CI-V address (hex)", address),
            ("JS8Call band", band), ("Dial frequency (MHz)", dial), ("PTT delay (seconds)", delay), ("JS8 transmit speed", speed), ("Simultaneous receive", multiDecode),
            ("Transmit audio offset (Hz)", offset), ("Public group", group), ("Inbox relay callsign", relay), ("Automatic replies", auto),
            ("CQ auto-reply", cq), ("Station info (sent over HF)", info), ("Heartbeat retry", retry), ("Command auto speed", autoSpeed),
            ("Repeat broadcast text", repeatText), ("Repeat interval (minutes)", repeatMinutes), ("Heartbeat interval (minutes)", heartbeatMinutes)
        })
        {
            int row = layout.RowStyles.Count;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = caption, Anchor = AnchorStyles.Left, AutoSize = true }, 0, row);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.AccessibleName = caption;
            layout.Controls.Add(control, 1, row);
        }
        var note = new Label { Text = "With Manual tuning, set the frequency and USB mode on the radio.\nWith a Hamlib model, set the radio’s USB or data mode on the rig. For CAT PTT, select CAT.\nStart repeating broadcasts from Chat. Heartbeat controls are on the HFLink toolbar.\nCQ auto-reply must be enabled again after changing bands, stopping the modem or restarting Command.", AutoSize = true, Margin = new Padding(3, 8, 3, 4) };
        layout.Controls.Add(note);
        layout.SetColumnSpan(note, 2);
        var save = new HfLinkTheme.ActionButton { Text = "Save and start modem", AutoSize = true, Primary = true };
        var cancel = new HfLinkTheme.ActionButton { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(19, 6, 19, 10) };
        actions.Controls.AddRange([save, cancel]);
        if (openArchive is not null)
        {
            var archive = new HfLinkTheme.ActionButton { Text = "Legacy message archive…", AutoSize = true };
            archive.Click += (_, _) => openArchive(this);
            actions.Controls.Add(archive);
        }
        Controls.Add(layout);
        Controls.Add(actions);
        CancelButton = cancel;
        AcceptButton = save;
        save.Click += (_, _) =>
        {
            try
            {
                var model = rig.SelectedItem as HamlibRig.Model;
                if (model is not null && !models.Contains(model))
                    throw new ArgumentException("This Hamlib model is unavailable. Reinstall MeshCore Command or select another radio.");
                Settings = (settings with { PublicGroup = group.Text, Relay = relay.Text,
                    HeartbeatMinutes = (int)heartbeatMinutes.Value, RetryOnHeartbeat = retry.Checked,
                    BroadcastSchedule = string.IsNullOrWhiteSpace(repeatText.Text) ? null : new(repeatText.Text, (int)repeatMinutes.Value),
                    Station = new(call.Text, grid.Text, (input.SelectedItem as Device)?.Id ?? "", (output.SelectedItem as Device)?.Id ?? "",
                        ptt.SelectedItem as string ?? "", serial.Text, delay.Value, ((Speed)speed.SelectedItem!).Value, (int)offset.Value, auto.Checked,
                        (int)(dial.Value * 1_000_000), rig.SelectedIndex == 0 ? "" : cat.Text, baud.SelectedItem is int rate ? rate : 0,
                        station?.TxAudioAttenuationDb ?? 0, info.Text,
                        model is not null ? Js8CatRadio.Hamlib : rig.SelectedIndex == 2 ? Js8CatRadio.IcomIc7610 : Js8CatRadio.YaesuFt450,
                        (int)address.Value,
                        (HfReceiveChannel)receiveChannel.SelectedIndex, model?.Id ?? 0, autoSpeed.Checked, multiDecode.Checked,
                        DisableCatFlowControl: model is not null && noCatFlowControl.Checked) }).Validate();
                ReplyToCq = cq.Checked;
                DialogResult = DialogResult.OK;
            }
            catch (ArgumentException error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        HfLinkTheme.Apply(this);
    }

    protected override void OnLoad(EventArgs e)
    {
        var area = Screen.FromControl(Owner ?? this).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        MinimumSize = new Size(Math.Min(660, area.Width), Math.Min(440, area.Height));
        base.OnLoad(e);
    }

    internal static NumericUpDown DialInput(int hz) => new()
    {
        Minimum = .1m, Maximum = 56m, DecimalPlaces = 6, Increment = .001m,
        Value = hz / 1_000_000m, Width = 140, AccessibleName = "Dial frequency in MHz"
    };

    private static ComboBox Choices(object[] items)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
        box.Items.AddRange(items);
        return box;
    }

    private static ComboBox AudioDevices(DataFlow flow, string? selection)
    {
        using var enumerator = new MMDeviceEnumerator();
        var items = new List<Device>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (device) items.Add(new Device(device.ID, device.FriendlyName));
        }
        if (!string.IsNullOrEmpty(selection) && items.All(item => item.Id != selection))
            items.Add(new Device(selection, "Previously selected device (unavailable)"));
        var box = Choices(items.OrderBy(item => item.Name).Cast<object>().ToArray());
        box.SelectedItem = items.FirstOrDefault(item => item.Id == selection);
        return box;
    }
}
