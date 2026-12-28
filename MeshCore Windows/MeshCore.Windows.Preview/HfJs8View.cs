using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View : UserControl
{
    private const int BandActivityLimit = 250;
    private static readonly HfMessageFormat[] LegacyFormats = [HfMessageFormat.HfLink, HfMessageFormat.MercuryChat, HfMessageFormat.MercuryBroadcast];
    private readonly HfLink _store;
    private readonly Js8ManagedModem _modem = new();
    private readonly HfWaterfallView _waterfall = new();
    private const int WaterfallHeight = 205;
    private readonly RowStyle _waterfallRow = new(SizeType.Absolute, WaterfallHeight);
    private readonly TableLayoutPanel _waterfallArea = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
    private bool _splitLayout;
    private readonly HfReceiveStatistics _receiveStatistics = new();
    private readonly bool _connectAllowed;
    private readonly Js8PhyLab? _lab;
    private IReadOnlySet<string> _commandContacts;
    private readonly System.Windows.Forms.Timer _broadcastTimer = new(), _heartbeatTimer = new();
    private readonly Button _heartbeatButton, _heartbeatNow, _cq;
    private sealed record QueueProbe(long Id, TaskCompletionSource<int> Response, System.Windows.Forms.Timer? Timer)
    {
        internal bool Cancelled { get; private set; }
        internal void Cancel()
        {
            Cancelled = true;
            Response.TrySetCanceled();
        }
    }
    private readonly Button _repeatBroadcast;
    private readonly Label _repeatStatus = new() { AutoSize = true, Visible = false, Anchor = AnchorStyles.Left };
    private QueueProbe? _queueProbe;
    private readonly Action<HfMessage> _received;
    private readonly Action<HfInboxUnread>? _unreadChanged;
    private readonly Button _inboxAlert;
    private readonly System.Windows.Forms.Timer _alertPulse = new() { Interval = 800 };
    private readonly System.Windows.Forms.Timer _managedPttWatchdog = new();
    private HfInboxUnread _unread = new();
    private readonly TabControl _tabs = new HfLinkTheme.Tabs { Dock = DockStyle.Fill };
    private readonly TabPage _inbox = new("Inbox") { Name = "hfLinkInboxTab" }, _chat = new("Chat"),
        _contacts = new("Contacts"), _stats = new("Stats") { Name = "hfLinkStatsTab" };
    private readonly HfContactStatsView _contactStats = new();
    private readonly TextBox _chatSearch = new() { Name = "hfLinkChatSearchText", Width = 240, Visible = false,
        AccessibleName = "Search Chat", PlaceholderText = "Search saved Chat" };
    private bool _hideHeartbeats, _settingsDialogOpen;
    private static readonly Regex Heartbeat = new(@"\A(?:…\s*)?(?:[A-Z0-9/]+:\s*)?(?:@HB\b|@ALLCALL\s+(?:HB|HEARTBEAT)\b|[A-Z0-9/]+\s+(?:HB|HEARTBEAT)\s+SNR\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private sealed record ChatRow(Js8BandDecode? Band, HfMessage? Message)
    {
        public DateTimeOffset Time => Message?.Created ?? Band!.Time;
        public int? DecodeSpeed => Message?.Js8DecodeSpeed ?? Band?.Speed;
        public string Text => Message is { } item ? $"{item.From}: {item.To} {item.Text}" : Band!.Text;
        public object Key => Message is { } item ? item.Id : (Band!.Time, Band.Dial, Band.Offset, Band.Speed, Band.Directed);
        public string Kind => Message switch
        {
            { Incoming: true } => "Public RX",
            { Format: HfMessageFormat.Js8Public } sent => $"Public TX · {sent.Status}",
            { Format: HfMessageFormat.Js8Relay } sent => $"Relay TX · {sent.Status}",
            { Format: HfMessageFormat.Js8CqReply } sent => $"CQ reply TX · {sent.Status}",
            { } sent => $"Direct TX · {MessageStatus(sent)}",
            _ => "Band"
        };
    }
    private const string CommandContactColumn = "hfLinkCommandContact";
    private sealed record ContactRow(HfHeardStation Station, int? Snr);
    private readonly HfVirtualGrid<HfMessage> _inboxRows = MessageGrid();
    private readonly TextBox _inboxBody = new()
    {
        Name = "hfLinkInboxBody", AccessibleName = "Selected message", Dock = DockStyle.Fill,
        Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
        Height = 84, PlaceholderText = "Select a message to read it."
    };
    private readonly HfVirtualGrid<ContactRow> _contactRows;
    private readonly TextBox _contactSearch = new()
    {
        Name = "hfLinkContactSearch", Dock = DockStyle.Fill,
        PlaceholderText = "Search callsigns or grid locators", AccessibleName = "Search HFLink contacts"
    };
    private readonly HfVirtualGrid<ChatRow> _chatRows = new(row => row.Key,
        ("Time", row => row.Time.ToLocalTime().ToString("HH:mm:ss")),
        ("Dial", row => (row.Band?.Dial ?? row.Message?.Js8DialHz) is { } dial ? $"{dial / 1_000_000m:0.000000} MHz" : ""),
        ("Offset", row => row.Band is { } band ? $"{band.Offset} Hz" : ""),
        ("SNR", row => row.Band?.Snr is { } snr ? $"{snr} dB" : ""), ("Activity", row => row.Kind), ("Message", row => row.Text), ("Speed", row => DecodeSpeedLabel(row.DecodeSpeed)));
    private readonly HashSet<TabPage> _dirtyTabs = [];
    private readonly System.Windows.Forms.Timer _rowRefresh = new() { Interval = 200 };
    private int _bandRowsToShow = BandActivityLimit;
    private readonly TextBox _destination = new() { Name = "hfLinkDestination", Width = 120, MaxLength = 15, AccessibleName = "Destination callsign" };
    private readonly TextBox _draft = new() { Width = 400, MaxLength = 180, AccessibleName = "JS8 message" };
    private readonly TextBox _broadcastDraft = new() { Width = 400, MaxLength = 180, AccessibleName = "Broadcast message" };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 7) };
    private readonly Label _activity = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _target = new() { Text = "To", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _send, _broadcast, _leaveAtRelay, _checkRelay, _retrieve, _reply;
    private readonly Button _installJs8, _waterfallToggle, _stopTx, _back, _tuneAntenna;
    private readonly ComboBox _band = new()
    {
        Name = "hfLinkToolbarBand", AccessibleName = "JS8 band", DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 180, Anchor = AnchorStyles.Left
    };
    private readonly HfContactsMap? _contactMap;
    private readonly Dictionary<string, int> _snr = new(StringComparer.Ordinal);
    private Js8LinkSettings _settings;
    private CancellationTokenSource? _lifetime;
    private Task? _connection;
    private Js8CallClient? _client;
    private CancellationTokenSource? _installerDownload;
    private string _callsign = "";
    private bool _sending;
    private bool _txHalted;
    private bool _haltInProgress;
    private readonly Button _resumeModem;
    private bool _leaving;
    private bool _resumeManagedAfterLab;
    private bool _js8Installed;
    private bool _showWaterfall = true;
    private bool _waterfallStarted;
    private int? _relayMessageId;

    public HfJs8View(string directory, bool connectAllowed, Func<Task> returnToRadio, Action<HfMessage> received,
        HfContactsMap? contactMap = null, Action<HfInboxUnread>? unreadChanged = null, bool showLab = false)
    {
        _store = new HfLink(Path.Combine(directory, "hflink-native.sqlite3"), stationSimulation: false);
        _settings = _store.Js8Settings();
        _showWaterfall = _settings.ShowWaterfall;
        _hideHeartbeats = _settings.HideHeartbeats;
        _commandContacts = _store.Js8CommandContacts();
        _contactRows = new(row => row.Station.Callsign,
            ("Callsign", row => row.Station.Callsign), ("Last heard", row => row.Station.LastHeard.ToLocalTime().ToString("g")),
            ("SNR", row => row.Snr is { } snr ? $"{snr} dB" : ""), ("Grid locator", row => row.Station.Grid),
            ("Command contact", row => _commandContacts.Contains(row.Station.Callsign)));
        var drafts = _store.LoadJs8Drafts();
        _destination.Text = drafts.Destination;
        _draft.Text = drafts.Direct;
        _broadcastDraft.Text = drafts.Broadcast;
        string? phy = showLab ? Js8PhyLab.Executable() : null;
        _connectAllowed = connectAllowed;
        _nativeAckTimer.Tick += async (_, _) => await SendPendingNativeAcknowledgementAsync();
        _received = received;
        _unreadChanged = unreadChanged;
        _contactMap = contactMap;
        Dock = DockStyle.Fill;
        AccessibleName = "HFLink for JS8Call";
        Font = new Font("Segoe UI", 10);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(14) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(_waterfallRow);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        _back = Button("Back to radio", returnToRadio);
        _back.Name = "hfLinkBack";
        var settings = Button("Settings", ConfigureAsync);
        settings.Name = "hfLinkJs8Settings";
        _installJs8 = Button("Install JS8Call…", InstallJs8Async);
        _installJs8.Visible = false;
        _waterfallToggle = Button(_showWaterfall ? "Hide waterfall" : "Show waterfall", () =>
        {
            if (SaveReceiveViewSettings(_settings with { ShowWaterfall = !_showWaterfall }))
            {
                _showWaterfall = _settings.ShowWaterfall;
                RefreshWaterfall();
            }
            return Task.CompletedTask;
        });
        _stopTx = Button("Stop TX", () => StopTransmissionAsync());
        _stopTx.Name = "hfLinkStopTx";
        _managedPttWatchdog.Tick += async (_, _) =>
        {
            _managedPttWatchdog.Stop();
            await StopTransmissionAsync(watchdog: true);
        };
        _resumeModem = Button("Resume modem", async () =>
        {
            if (_haltInProgress || !_txHalted) return;
            if (_catRxUnconfirmed && _nativeRx is { IsCompleted: false })
            {
                _haltInProgress = true;
                SetActions();
                try { await StopNativeModemAsync(); }
                finally { _haltInProgress = false; }
            }
            _txHalted = false;
            _activity.Text = "";
            SetActions();
            StartNativeModem();
        });
        _resumeModem.Name = "hfLinkResumeModem";
        _band.Items.AddRange(HfJs8SettingsDialog.BandPresets.ToArray());
        RefreshBandSelection();
        _band.SelectionChangeCommitted += async (_, _) =>
        {
            try
            {
                if (_band.SelectedItem is HfJs8SettingsDialog.BandPreset preset) await SetDialAsync(preset.Hz);
            }
            catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or SocketException or
                TimeoutException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
            {
                SetStatus("HFLink band change failed. " + error.Message);
            }
            finally { RefreshBandSelection(); }
        };
        _heartbeatButton = Button("Start heartbeat…", ToggleHeartbeatAsync);
        _heartbeatButton.Name = "hfLinkHeartbeat";
        _heartbeatNow = Button("HB Now", SendHeartbeatNowAsync);
        _heartbeatNow.Name = "hfLinkHeartbeatNow";
        _heartbeatNow.AccessibleDescription = "Send one JS8 heartbeat on the current dial frequency.";
        _cq = Button("CQ…", SendCqAsync, primary: true);
        _cq.Name = "hfLinkCq";
        _cq.AccessibleDescription = "Call CQ to @ALLCALL with the configured station callsign and grid.";
        var title = new Label
        {
            Text = "HFLink", AutoSize = true, Anchor = AnchorStyles.Left,
            Font = new Font("Segoe UI", 14, FontStyle.Bold), Margin = new Padding(8, 0, 14, 0)
        };
        _checkRadio = Button("Check setup…", CheckRadioAsync);
        _checkRadio.Name = "hfLinkCheckRadio";
        _tuneAntenna = Button("Tune antenna…", TuneAntennaAsync);
        _tuneAntenna.Name = "hfLinkTuneAntenna";
        _tuneAntenna.AccessibleDescription = "Run the FT-450 antenna tuner on the current dial frequency.";
        var toolbar = Row(_back, title, settings, _checkRadio, _band, _tuneAntenna, _heartbeatButton, _heartbeatNow, _cq, _installJs8,
            _waterfallToggle, _activity, _catReceive, _stopTx, _resumeModem);
        toolbar.Margin = new Padding(0, 0, 0, 5);
        _inboxAlert = Button("New message in HFLink", () =>
        {
            OpenUnreadInbox();
            return Task.CompletedTask;
        });
        _inboxAlert.Name = "hfLinkUnreadAlert";
        _inboxAlert.Visible = false;
        _alertPulse.Tick += (_, _) => PaintInboxAlert(dim: _inboxAlert.BackColor == Color.FromArgb(146, 37, 50));
        VisibleChanged += (_, _) =>
        {
            if (!Disposing && !IsDisposed)
                _alertPulse.Enabled = _unread.Count > 0 && Visible && !SystemInformation.HighContrast && SystemInformation.IsMenuAnimationEnabled;
        };
        toolbar.Controls.Add(_inboxAlert);
        toolbar.Controls.SetChildIndex(_inboxAlert, 2);
        toolbar.Controls.Add(_repeatStatus);
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(_status, 0, 1);
        _autoRxAudio = Button("Auto RX level", AutoRxAudioAsync);
        _autoRxAudio.Name = "hfLinkAutoRxAudio";
        _waterfallArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _waterfallArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var radioDetails = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        radioDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        radioDetails.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _receiveStatistics.Reset(_settings.Station?.Speed, _settings.Station?.MultiDecode == true);
        radioDetails.Controls.Add(_receiveStatistics, 0, 0);
        radioDetails.Controls.Add(CreateAudioControls(), 1, 0);
        _waterfallArea.Controls.Add(_waterfall, 0, 0);
        _waterfallArea.Controls.Add(radioDetails, 1, 0);
        layout.Controls.Add(_waterfallArea, 0, 2);
        _tabs.Name = "hfLinkJs8Tabs";
        _tabs.TabPages.AddRange([_chat, _contacts]);
        if (phy is not null)
        {
            _lab = new Js8PhyLab(phy, _settings.Station, _connectAllowed ? LabTransmitAsync : null);
            _lab.TransmitStateChanged += SetActions;
            var labTab = new TabPage("HF Lab");
            labTab.Controls.Add(_lab);
            _tabs.TabPages.Add(labTab);
        }
        _stats.Controls.Add(_contactStats);
        _tabs.TabPages.AddRange([_inbox, _stats]);
        layout.Controls.Add(_tabs, 0, 3);

        _checkRelay = Button("Check relay", () => RelayQueryAsync(null));
        _retrieve = Button("Retrieve message", () => RelayQueryAsync(_relayMessageId));
        _reply = Button("Reply", () =>
        {
            if (InboxReplyDestination() is { } destination)
            {
                ComposeTo(destination);
                _draft.Select(_draft.TextLength, 0);
                SetStatus($"Replying to {destination}.");
            }
            return Task.CompletedTask;
        });
        _reply.Name = "hfLinkReply";
        _reply.Enabled = false;
        _inboxRows.Name = "hfLinkInbox";
        _inboxRows.Columns[3].Width = 168;
        var resendColumn = new DataGridViewButtonColumn
        {
            Name = "hfLinkResend", HeaderText = "Action", Width = 86, FlatStyle = FlatStyle.Flat,
            ToolTipText = "Resend an unacknowledged direct message"
        };
        _inboxRows.Columns.Add(resendColumn);
        resendColumn.DisplayIndex = 4;
        _inboxRows.Columns[5].DisplayIndex = 5;
        _inboxRows.Columns[5].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _inboxRows.Columns[5].Width = 82;
        _inboxRows.Columns[4].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _inboxRows.CellValueNeeded += (_, args) =>
        {
            if (args.ColumnIndex == resendColumn.Index)
                args.Value = _inboxRows.ItemAt(args.RowIndex)?.CanResendJs8 == true ? "Resend" : "";
        };
        _inboxRows.CellPainting += (_, args) =>
        {
            if (args.ColumnIndex != resendColumn.Index || args.RowIndex < 0 ||
                _inboxRows.ItemAt(args.RowIndex)?.CanResendJs8 == true) return;
            args.Paint(args.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground &
                ~DataGridViewPaintParts.ContentBackground & ~DataGridViewPaintParts.Focus);
            args.Handled = true;
        };
        _inboxRows.CellFormatting += (_, args) =>
        {
            if (args.ColumnIndex != 3 ||
                _inboxRows.ItemAt(args.RowIndex) is not { Incoming: false, Format: HfMessageFormat.Js8Direct } message) return;
            if (message.Status == HfStatus.Sending && message.Id == _outgoingId)
                args.Value = _outgoingProgress;
            if (SystemInformation.HighContrast || args.CellStyle is not { } style) return;
            if (message.Status == HfStatus.Delivered)
                style.ForeColor = style.SelectionForeColor = Color.FromArgb(128, 242, 174);
            else if (message.CanResendJs8)
                style.ForeColor = style.SelectionForeColor = Color.FromArgb(255, 173, 105);
        };
        _inboxRows.CellContentClick += async (_, args) =>
        {
            if (args.ColumnIndex != resendColumn.Index || _inboxRows.ItemAt(args.RowIndex) is not { CanResendJs8: true } message)
                return;
            try { await ResendAsync(message); }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or OperationCanceledException or TimeoutException or UnauthorizedAccessException or Win32Exception or System.Runtime.InteropServices.COMException or JsonException or Microsoft.Data.Sqlite.SqliteException) { if (!_txHalted) SetStatus(error.Message); }
        };
        _inboxRows.CurrentCellChanged += (_, _) => RefreshInboxSelection();
        _inboxRows.CellClick += (_, args) => { if (args.RowIndex >= 0) ReadSelectedInboxMessage(); };
        _inboxRows.CellDoubleClick += (_, args) =>
        {
            if (args.ColumnIndex < 0 || args.ColumnIndex == resendColumn.Index ||
                _inboxRows.ItemAt(args.RowIndex) is not { } message) return;
            string speed = message.Incoming ? $" · Decoded speed {DecodeSpeedLabel(message.Js8DecodeSpeed)}" : "";
            ShowMessageReader(message.Text, $"{message.From} → {message.To} · {message.Created.ToLocalTime():g}{speed}");
        };
        _inboxRows.KeyUp += (_, args) =>
        {
            if (args.KeyCode is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Enter)
                ReadSelectedInboxMessage();
        };
        var inboxFooter = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 2 };
        inboxFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inboxFooter.RowStyles.Add(new RowStyle(SizeType.Absolute, _inboxBody.Height + _inboxBody.Margin.Vertical));
        inboxFooter.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inboxFooter.Controls.Add(_inboxBody, 0, 0);
        inboxFooter.Controls.Add(Row(_reply, _checkRelay, _retrieve, DeleteButton(_inboxRows)), 0, 1);
        AddGrid(_inbox, _inboxRows, inboxFooter);
        _repeatBroadcast = Button("Start repeat…", ToggleRepeatBroadcastAsync);
        _repeatBroadcast.Name = "hfLinkRepeatBroadcast";
        _broadcastTimer.Tick += async (_, _) => await RepeatBroadcastAsync();
        _heartbeatTimer.Tick += async (_, _) => await SendHeartbeatAsync();
        _chatRows.Name = "hfLinkChat";
        _chatRows.Columns[6].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _chatRows.Columns[6].Width = 82;
        _chatRows.Columns[6].DisplayIndex = 4;
        _chatRows.Columns[5].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _chatRows.Columns[4].Width = 192;
        _chatRows.CellDoubleClick += (_, args) =>
        {
            if (args.ColumnIndex >= 0 && _chatRows.ItemAt(args.RowIndex) is { } row)
                ShowMessageReader(row.Text, $"{row.Time.ToLocalTime():g} · {row.Kind} · Decoded speed {DecodeSpeedLabel(row.DecodeSpeed)}");
        };
        var earlier = Button("Show earlier activity", () =>
        {
            _bandRowsToShow += BandActivityLimit;
            MarkRowsDirty(_chat);
            RefreshVisibleRows();
            return Task.CompletedTask;
        });
        var search = Button("Search", () =>
        {
            _chatSearch.Visible = !_chatSearch.Visible;
            if (_chatSearch.Visible) _chatSearch.Focus();
            else _chatSearch.Clear();
            return Task.CompletedTask;
        });
        search.Name = "hfLinkChatSearch";
        _chatSearch.TextChanged += (_, _) => MarkRowsDirty(_chat);
        var heartbeats = new CheckBox { Name = "hfLinkHideHeartbeats", Text = "Hide heartbeats", AutoSize = true,
            Anchor = AnchorStyles.Left, Checked = _hideHeartbeats };
        heartbeats.CheckedChanged += (_, _) =>
        {
            if (heartbeats.Checked == _hideHeartbeats) return;
            if (!SaveReceiveViewSettings(_settings with { HideHeartbeats = heartbeats.Checked }))
            {
                heartbeats.Checked = _hideHeartbeats;
                return;
            }
            _hideHeartbeats = _settings.HideHeartbeats;
            MarkRowsDirty(_chat);
            RefreshVisibleRows();
        };
        var deleteBroadcast = Button("Delete saved broadcast…", () =>
        {
            if (_chatRows.SelectedItem?.Message is { Format: HfMessageFormat.Js8Public } message && ConfirmDelete(message, this, publicBroadcast: true))
            {
                MarkRowsDirty(_chat);
                RefreshVisibleRows();
            }
            return Task.CompletedTask;
        });
        deleteBroadcast.Name = "hfLinkDeleteBroadcast";
        _chatRows.SelectionChanged += (_, _) => deleteBroadcast.Enabled = _chatRows.SelectedItem?.Message?.Format == HfMessageFormat.Js8Public;
        deleteBroadcast.Enabled = false;
        AddGrid(_chat, _chatRows, Row(earlier, heartbeats, search, _chatSearch, deleteBroadcast, _repeatBroadcast));
        var contactMessage = Button("Message station", () =>
        {
            if (_contactRows.SelectedItem?.Station is { } station) ComposeTo(station.Callsign);
            return Task.CompletedTask;
        });
        _contactRows.CellDoubleClick += (_, args) =>
        {
            if (args.RowIndex >= 0 && args.ColumnIndex != _contactRows.Columns[CommandContactColumn]?.Index &&
                _contactRows.ItemAt(args.RowIndex)?.Station is { } station) ComposeTo(station.Callsign);
        };
        var showAllContacts = Button("Show all on map", () =>
        {
            _contactMap?.FocusContact(null);
            return Task.CompletedTask;
        });
        showAllContacts.Visible = _contactMap is not null;
        showAllContacts.Name = "hfLinkShowAllContacts";
        _contactRows.Name = "hfLinkContacts";
        _contactRows.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _contactRows.ReadOnly = false;
        _contactRows.Columns.RemoveAt(_contactRows.Columns.Count - 1);
        foreach (DataGridViewColumn column in _contactRows.Columns)
        {
            column.ReadOnly = true;
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        }
        var commandColumn = new DataGridViewCheckBoxColumn
        {
            Name = CommandContactColumn, HeaderText = "Command contact",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            ToolTipText = "Checked for a Command contact. Leave unchecked for a JS8Call contact."
        };
        _contactRows.Columns.Add(commandColumn);
        _contactRows.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_contactRows.IsCurrentCellDirty && _contactRows.CurrentCell?.OwningColumn == commandColumn)
                _contactRows.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _contactRows.CellValuePushed += (_, args) =>
        {
            if (args.ColumnIndex == commandColumn.Index && args.Value is bool enabled &&
                _contactRows.ItemAt(args.RowIndex)?.Station is { } station)
                SaveCommandContact(station.Callsign, enabled);
        };
        _contactRows.Columns[1].FillWeight = 150;
        _contactRows.Columns[2].FillWeight = 65;
        _contactRows.CurrentCellChanged += (_, _) =>
        {
            if (_contactRows.UpdatingItems || _tabs.SelectedTab != _contacts) return;
            _contactMap?.FocusContact(_contactRows.SelectedItem?.Station.Callsign);
            RefreshContactLink();
        };
        _contactRows.CellClick += (_, args) =>
        {
            if (args.RowIndex >= 0) _contactMap?.FocusContact(_contactRows.ItemAt(args.RowIndex)?.Station.Callsign);
        };
        _contactSearch.TextChanged += (_, _) =>
        {
            MarkRowsDirty(_contacts);
            RefreshVisibleRows();
        };
        var list = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        list.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        list.Controls.Add(_contactSearch, 0, 0);
        list.Controls.Add(_contactRows, 0, 1);
        list.Controls.Add(_contactLink, 0, 2);
        list.Controls.Add(Row(contactMessage, showAllContacts), 0, 3);
        if (_contactMap is null) _contacts.Controls.Add(list);
        else
        {
            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _contactMap.Dock = DockStyle.Fill;
            split.Controls.Add(list, 0, 0);
            split.Controls.Add(_contactMap, 1, 0);
            _contacts.Controls.Add(split);
        }
        _send = Button("Send direct…", () => SendAsync(publicChat: false), primary: true);
        _broadcast = Button("Broadcast…", () => SendAsync(publicChat: true), primary: true);
        _broadcast.Name = "hfLinkSendBroadcast";
        _broadcastDraft.Name = "hfLinkBroadcastDraft";
        _draft.Name = "hfLinkDirectDraft";
        _leaveAtRelay = Button("Leave at relay…", () => SendAsync(publicChat: false, viaRelay: true));
        _checkCommandLink = Button("Check Command link…", CheckCommandLinkAsync);
        _sendConfirmed = Button("Send confirmed…", () => SendAsync(publicChat: false, confirmed: true));
        layout.Controls.Add(Row(_target, _destination,
            _draft, _broadcastDraft, _send, _broadcast, _checkCommandLink, _sendConfirmed, _leaveAtRelay), 0, 4);
        _rowRefresh.Tick += (_, _) =>
        {
            _rowRefresh.Stop();
            RefreshVisibleRows();
        };
        _tabs.SelectedIndexChanged += async (_, _) =>
        {
            RefreshVisibleRows();
            SetActions();
            if (_tabs.SelectedTab == _contacts && _contactMap is not null) await _contactMap.LoadAsync();
        };
        _destination.TextChanged += (_, _) => SetActions();
        _draft.TextChanged += (_, _) => SetActions();
        SizeChanged += (_, _) => UpdateWorkspaceSizing();
        SendOnEnter(_draft, _send);
        SendOnEnter(_broadcastDraft, _broadcast);
        HfLinkTheme.Apply(this);
        SetStatus(_connectAllowed ? "Configure your HF station in Settings." : "JS8Call connection is disabled in this test or preview.");
        RefreshUnread();
        MarkRowsDirty(_inbox, _chat, _contacts, _stats);
        SetActions();
    }

    public void EnterView()
    {
        _leaving = false;
        ReadRxAudioLevel();
        RefreshWaterfall();
        RefreshVisibleRows();
        StartNativeModem();
    }

    public async Task LeaveViewAsync(bool restartManagedAfterLab = true)
    {
        _leaving = true;
        SaveDrafts();
        StopWaterfall();
        _rowRefresh.Stop();
        if (_lab is not null) await _lab.StopAsync();
        if (_resumeManagedAfterLab && restartManagedAfterLab) StartNativeModem();
        _resumeManagedAfterLab = false;
    }

    public async Task StopAsync()
    {
        StopSchedules();
        await LeaveViewAsync(restartManagedAfterLab: false);
        await StopNativeModemAsync();
        await StopManagedModemAsync();
    }

    private async Task StopManagedModemAsync(bool emergency = false)
    {
        _managedPttWatchdog.Stop();
        var lifetime = _lifetime;
        var connection = _connection;
        try
        {
            var cancelled = lifetime?.CancelAsync() ?? Task.CompletedTask;
            if (emergency) await _modem.StopAsync(emergency: true);
            await cancelled;
            if (connection is not null) await connection;
        }
        finally
        {
            lifetime?.Dispose();
            _lifetime = null;
            _connection = null;
            if (!emergency) await _modem.StopAsync();
        }
    }

    private bool SaveReceiveViewSettings(Js8LinkSettings settings)
    {
        try
        {
            _store.SaveJs8Settings(settings);
            _settings = settings;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            SetStatus($"Could not save HFLink display settings. {error.Message}");
            return false;
        }
    }

    private void SaveDrafts() => _store.SaveJs8Drafts(new(_destination.Text, _draft.Text, _broadcastDraft.Text));

    private void RefreshWaterfall()
    {
        _waterfall.Visible = _showWaterfall;
        _audioControls.Visible = _showWaterfall;
        UpdateWorkspaceSizing();
        _waterfallToggle.Text = _showWaterfall ? "Hide waterfall" : "Show waterfall";
        SetAutoRxAction();
        if (!_showWaterfall || !Visible)
        {
            StopWaterfall();
            return;
        }
        if (_connectAllowed && _settings.Station is { } station)
        {
            if (_waterfallStarted) return;
            _waterfall.Start(simulation: false, () => station.Input, station.ReceiveChannel);
            _waterfallStarted = true;
        }
        else _waterfall.ShowStatus("Choose the radio's receive audio input in HFLink Settings.");
    }

    private void StopWaterfall()
    {
        _rxCalibration = null;
        _waterfall.Stop();
        _waterfallStarted = false;
    }

    private async Task ConnectLoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var client = new Js8CallClient();
            try
            {
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    connect.CancelAfter(TimeSpan.FromSeconds(3));
                    await client.ConnectAsync(_modem.Port, connect.Token);
                }
                _client = client;
                SetStatus("Connecting to the HFLink modem…");
                using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
                var poll = PollAsync(client, session.Token);
                try
                {
                    while (true)
                    {
                        var read = client.ReadAsync(session.Token);
                        if (await Task.WhenAny(read, poll) == poll)
                        {
                            await session.CancelAsync();
                            try { await read; } catch (OperationCanceledException) { }
                            await poll;
                        }
                        HandleApiMessage(await read);
                    }
                }
                finally
                {
                    await session.CancelAsync();
                    try { await poll; } catch (OperationCanceledException) { }
                }
            }
            catch (Exception error) when (error is SocketException or IOException or InvalidDataException or JsonException or OperationCanceledException)
            {
                if (!stop.IsCancellationRequested)
                    SetStatus("Waiting for the HFLink modem. Check the audio devices and PTT port in Settings.");
            }
            catch (Microsoft.Data.Sqlite.SqliteException error)
            {
                SetStatus($"Could not update HFLink history. {error.Message}");
            }
            finally
            {
                _client = null;
                _callsign = "";
                _activity.Text = "";
                StopSchedules();
                SetActions();
            }
            if (!_modem.IsRunning)
            {
                if (!stop.IsCancellationRequested) SetStatus("The modem stopped. Reopen HFLink to start it again.");
                return;
            }
            if (!stop.IsCancellationRequested)
                try { await Task.Delay(3000, stop); } catch (OperationCanceledException) { }
        }
    }

    private static async Task PollAsync(Js8CallClient client, CancellationToken stop)
    {
        while (true)
        {
            await client.RequestAsync("STATION.GET_CALLSIGN", "", stop);
            await client.RequestAsync("RX.GET_CALL_ACTIVITY", "", stop);
            await client.RequestAsync("RX.GET_BAND_ACTIVITY", "", stop);
            await client.RequestAsync("INBOX.GET_MESSAGES", "", stop);
            await client.RequestAsync("RIG.GET_PTT", "", stop);
            await Task.Delay(15000, stop);
        }
    }

    internal void HandleApiMessage(Js8ApiMessage data, bool acknowledgeNative = false)
    {
        if (data.Type == "STATION.CALLSIGN")
        {
            if (!Js8CallClient.TryCall(data.Value, out string call) || call != _settings.Station?.Callsign)
                throw new IOException("Unexpected station on the HFLink modem port.");
            if (call.Length > 0 && call == _callsign) return;
            _callsign = call;
            _modem.KeepInBackground();
            SetStatus($"Modem connected · {_callsign}");
            _activity.Text = "RX";
            SetActions();
        }
        else if (data.Type is "RIG.PTT" or "RIG.PTT_STATUS" && _callsign.Length > 0 &&
            data.Params.ValueKind == JsonValueKind.Object && data.Params.TryGetProperty("PTT", out var ptt) &&
            ptt.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            bool on = ptt.GetBoolean();
            if (data.Type == "RIG.PTT" && _client is not null)
            {
                // Poll responses describe logical TX activity. Only the real PTT-off event clears the deadline.
                if (!on) _managedPttWatchdog.Stop();
                else if (!_txHalted && !_managedPttWatchdog.Enabled)
                {
                    int slotSeconds = new Js8ReceiveSlots(_settings.Station?.Speed ?? 0).PeriodSeconds;
                    _managedPttWatchdog.Interval = (slotSeconds + 5) * 1000;
                    _managedPttWatchdog.Start();
                }
            }
            _activity.Text = on || _managedPttWatchdog.Enabled ? "TX active" : "RX";
            SetActions();
        }
        else if (data.Type == "TX.QUEUE_DEPTH" && _queueProbe is { } probe &&
            data.Params.ValueKind == JsonValueKind.Object && data.Params.TryGetProperty("_ID", out var responseId) &&
            responseId.ValueKind == JsonValueKind.Number && responseId.TryGetInt64(out long id) && id == probe.Id &&
            Js8CallClient.Number(data.Params, "DEPTH") is >= 0 and var depth)
        {
            probe.Response.TrySetResult(depth);
        }
        else if (data.Type == "RX.CALL_ACTIVITY" && data.Params.ValueKind == JsonValueKind.Object)
        {
            _store.HearJs8Stations(data.Params.EnumerateObject()
                .Where(entry => Js8CallClient.TryCall(entry.Name, out _))
                .Select(entry => Heard(entry.Name, entry.Value)));
            MarkRowsDirty(_contacts);
        }
        else if (data.Type == "RX.SPOT" && Js8CallClient.TryCall(Js8CallClient.Text(data.Params, "CALL"), out string heard))
        {
            _store.HearJs8Stations([Heard(heard, data.Params)]);
            MarkRowsDirty(_contacts);
        }
        else if (data.Type == "RX.ACTIVITY")
        {
            if (AddBandDecode(data.Params, data.Value, rawFrame: true)) MarkRowsDirty(_chat);
        }
        else if (data.Type == "RX.BAND_ACTIVITY" && data.Params.ValueKind == JsonValueKind.Object)
        {
            bool changed = false;
            foreach (var entry in data.Params.EnumerateObject())
                changed |= AddBandDecode(entry.Value, Js8CallClient.Text(entry.Value, "TEXT"));
            if (changed) MarkRowsDirty(_chat);
        }
        else if (data.Type == "RX.DIRECTED" && Js8CallClient.DecodeReceived(data.Params, data.Value) is { } incoming)
        {
            string frame = string.IsNullOrWhiteSpace(data.Value) ? Js8CallClient.Text(data.Params, "TEXT") : data.Value;
            if (!string.IsNullOrWhiteSpace(frame))
            {
                if (!frame.StartsWith(incoming.From + ":", StringComparison.OrdinalIgnoreCase)) frame = $"{incoming.From}: {frame}";
                if (AddBandDecode(data.Params, frame, directed: true)) MarkRowsDirty(_chat);
            }
            _store.HearJs8Stations([Heard(incoming.From, data.Params)]);
            MarkRowsDirty(_contacts);
            if (acknowledgeNative && Js8CallClient.Number(data.Params, "DIAL") is int dial &&
                Js8CallClient.Number(data.Params, "OFFSET") is int commandOffset &&
                HandleCommandDelivery(incoming, dial, commandOffset, incoming.Speed)) return;
            if (incoming.Command == "ACK" && incoming.To == _callsign)
            {
                int? receiptSpeed = Js8CallClient.Number(data.Params, "SPEED") ?? (acknowledgeNative ? _settings.Station?.Speed : null);
                if (_store.AcknowledgeJs8(incoming, Js8CallClient.Number(data.Params, "DIAL"), receiptSpeed) is not null)
                {
                    MarkRowsDirty(_inbox, _contacts);
                    SetStatus($"Sent and Received · ACK from {incoming.From}");
                }
            }
            else if (StoreReceived(incoming, notify: true) && acknowledgeNative &&
                incoming.Command == "MSG" && incoming.To == _callsign &&
                _settings.Station is { AutoReply: true } station &&
                Js8CallClient.Number(data.Params, "OFFSET") is int offset)
                QueueNativeAcknowledgement(incoming.From, station with
                {
                    Speed = station.MultiDecode && incoming.Speed is 0 or 1 or 2 or 4 or 8 ? incoming.Speed.Value : station.Speed
                }, offset);
        }
        else if (data.Type == "INBOX.MESSAGES" && data.Params.ValueKind == JsonValueKind.Object &&
            data.Params.TryGetProperty("MESSAGES", out var messages) && messages.ValueKind == JsonValueKind.Array)
        {
            bool changed = false;
            foreach (var message in messages.EnumerateArray())
                if (Js8CallClient.Text(message, "type") is "READ" or "UNREAD" && message.TryGetProperty("params", out var fields) &&
                    Js8CallClient.DecodeReceived(fields) is { } stored)
                    changed |= StoreReceived(stored, notify: false, unread: Js8CallClient.Text(message, "type") == "UNREAD");
            if (changed) MarkRowsDirty(_inbox, _chat);
        }
    }

    private bool AddBandDecode(JsonElement parameters, string text, bool rawFrame = false, bool directed = false)
    {
        if (string.IsNullOrWhiteSpace(text) || Js8CallClient.Number(parameters, "OFFSET") is not int offset) return false;
        return _store.SaveJs8BandDecode(new(Js8CallClient.Time(parameters), Js8CallClient.Number(parameters, "DIAL"),
            offset, Js8CallClient.Number(parameters, "SNR"), rawFrame ? text : text.Trim(),
            rawFrame ? Js8CallClient.Number(parameters, "BITS") : null, Js8CallClient.Number(parameters, "SPEED"), directed));
    }

    private HfHeardStation Heard(string call, JsonElement parameters)
    {
        call = HfStation.Call(call);
        if (Js8CallClient.Number(parameters, "SNR") is { } snr) _snr[call] = snr;
        string grid = Maidenhead.Normalize(Js8CallClient.Text(parameters, "GRID"));
        return new(call, Js8CallClient.Time(parameters), HfMessageFormat.Js8Direct, false, grid);
    }

    private bool StoreReceived(Js8Received incoming, bool notify, bool unread = true, string? deliveryId = null)
    {
        if (incoming.From == _callsign || _callsign.Length == 0) return false;
        bool own = incoming.To == _callsign;
        bool publicChat = incoming.To == _settings.PublicGroup || incoming.To == "@ALLCALL";
        if (!own && !publicChat) return false;
        if (notify && own && incoming.From == _settings.Relay)
        {
            string pattern = incoming.Command == "YES" ? @"\AMSG ID ([0-9]+)(?: \+[0-9]+)?\z"
                : @"\bNEXT MSG ID ([0-9]+)(?: \+[0-9]+)?\z";
            var available = Regex.Match(incoming.Text, pattern);
            if (available.Success && int.TryParse(available.Groups[1].Value, out int id) && id > 0)
            {
                _relayMessageId = id;
                SetStatus($"Relay {incoming.From} has message {id} waiting.");
                SetActions();
            }
            else if (incoming.Command == "NO")
            {
                _relayMessageId = null;
                SetStatus($"Relay {incoming.From} reported no waiting messages.");
                SetActions();
            }
            if (incoming.Command is "YES" or "NO") return false;
        }
        if (incoming.Command is not ("" or "MSG") && !(publicChat && incoming.Command == "CQ")) return false;
        if (incoming.Text.Length == 0) return false;
        if (_store.RecordJs8Received(incoming, publicChat ? HfMessageFormat.Js8Public : HfMessageFormat.Js8Direct,
            unread, deliveryId) is not { } message) return false;
        if (message.Unread) RefreshUnread();
        if (notify)
        {
            MarkRowsDirty(publicChat ? _chat : _inbox);
            _received(message);
        }
        return true;
    }

    private static void SendOnEnter(TextBox draft, Button send)
    {
        draft.PreviewKeyDown += (_, args) => { if (args.KeyData == Keys.Enter) args.IsInputKey = true; };
        draft.KeyDown += (_, args) =>
        {
            if (args.KeyData != Keys.Enter) return;
            args.SuppressKeyPress = true;
            send.PerformClick();
        };
    }

    private async Task SendAsync(bool publicChat, bool viaRelay = false, bool confirmed = false)
    {
        var draft = publicChat ? _broadcastDraft : _draft;
        string to = publicChat ? _settings.PublicGroup : HfStation.Call(_destination.Text);
        if (to == _callsign) throw new ArgumentException("Choose a different station.");
        string body = draft.Text.Trim().ToUpperInvariant();
        string command = Js8CallClient.Compose(to, body, publicChat, viaRelay ? _settings.Relay : null);
        var format = viaRelay ? HfMessageFormat.Js8Relay : publicChat ? HfMessageFormat.Js8Public : HfMessageFormat.Js8Direct;
        string? deliveryId = null;
        if (confirmed)
        {
            if (!CommandLinkReady(to)) { SetStatus("Check the Command link before sending, or send standard JS8."); return; }
            if (body.Length > HfCommandDelivery.MaxTextLength)
            {
                if (body.Length > HfCommandParts.MaxTextLength)
                    throw new ArgumentException($"Confirmed messages support up to {HfCommandParts.MaxTextLength} characters.");
                if (await SendCommandPartsAsync(to, body, HfCommandDelivery.NewId()))
                {
                    draft.Clear();
                    SaveDrafts();
                }
                return;
            }
            deliveryId = HfCommandDelivery.NewId();
            command = HfCommandDelivery.Compose(to, "MSG", deliveryId, body);
        }
        if (await SubmitAsync(command, to, body, format, ackPeer: viaRelay ? _settings.Relay : null, deliveryId: deliveryId))
        {
            draft.Clear();
            SaveDrafts();
        }
    }

    private async Task RelayQueryAsync(int? id)
    {
        if (await SubmitAsync(Js8CallClient.RelayQuery(_settings.Relay, id), _settings.Relay,
            id is null ? "Check for waiting messages" : $"Retrieve message {id}", HfMessageFormat.Js8Relay) && id is not null && _relayMessageId == id)
        {
            _relayMessageId = null;
            SetActions();
        }
    }

    private async Task ResendAsync(HfMessage message)
    {
        if (!CanSendNative && (_sending || _client is null || _lifetime is null || _activity.Text != "RX"))
        {
            SetStatus("Wait for the HFLink modem to be ready before resending.");
            return;
        }
        if (_callsign != message.From)
        {
            SetStatus($"Switch to {message.From} to resend this message.");
            return;
        }
        if (message.Js8DeliveryId is not null && (!NativeReady || !CommandLinkReady(message.To)))
        {
            SetStatus($"Check the Command link with {message.To} before resending this message.");
            return;
        }
        if (message.Js8Fragmented && message.Js8DeliveryId is { } fragmentedId)
        {
            await SendCommandPartsAsync(message.To, message.Text, fragmentedId, resend: message);
            return;
        }
        string command = message.Js8DeliveryId is { } deliveryId
            ? HfCommandDelivery.Compose(message.To, "MSG", deliveryId, message.Text)
            : Js8CallClient.Compose(message.To, message.Text, publicMessage: false);
        if (!ConfirmTransmission(command, resend: true, note: message.Js8DeliveryId is not null && _settings.Station is { } station
            ? $"JS8 speed: {HfJs8SettingsDialog.SpeedName(station.Speed)}" : null)) return;
        if (NativeReady)
        {
            if (CanSendNative && (message.Js8DeliveryId is null || CommandLinkReady(message.To)))
                await SubmitNativeMessageAsync(command, message.To, message.Text, message.Format, resend: message.Id,
                    deliveryId: message.Js8DeliveryId);
            return;
        }
        await SendWhenIdleAsync(null, "Resend", (client, token) => _store.SubmitJs8Async(
            _callsign, message.To, message.Text, message.Format, () => client.RequestAsync("TX.SEND_MESSAGE", command, token),
            dialHz: _settings.Station?.DialHz, resend: message.Id), refreshTab: _inbox);
    }

    internal async Task SubmitNativeMessageAsync(string command, string to, string body, HfMessageFormat format,
        string? ackPeer = null, Guid? resend = null, string? deliveryId = null, int? txOffset = null, bool heartbeatRetry = false, int? commandSpeed = null)
    {
        var (station, executable) = PrepareNativeTransmit();
        if (commandSpeed is { } speed) station = station with { Speed = speed };
        if (txOffset is >= 100 and <= 3500) station = station with { Offset = txOffset.Value };
        _sending = true;
        try
        {
            await _store.SubmitJs8Async(_callsign, to, body, format, () => SendNativeAsync(command, station, executable),
                dialHz: station.DialHz, ackPeer: ackPeer, resend: resend, deliveryId: deliveryId, heartbeatRetry: heartbeatRetry,
                started: format == HfMessageFormat.Js8Direct ? BeginOutgoing : null);
            if (!_txHalted) SetStatus(format == HfMessageFormat.Js8Direct
                ? "Transmission finished. Listening for a receipt." : "Transmission finished. Receiving.");
        }
        finally
        {
            _sending = false;
            if (!IsDisposed) { EndOutgoing(); MarkRowsDirty(MessageTab(format), _contacts); SetActions(); }
        }
    }

    private async Task RunNativeScheduledAsync(string command, string to, string body)
    {
        try { await SubmitNativeMessageAsync(command, to, body, HfMessageFormat.Js8Public); }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or
            ArgumentException or TimeoutException or UnauthorizedAccessException or Win32Exception or
            System.Runtime.InteropServices.COMException or JsonException)
        {
            if (!_txHalted) SetStatus(error.Message);
        }
    }

    private bool ConfirmTransmission(string command, bool resend = false, string? note = null) =>
        MessageBox.Show(this, $"{(resend ? "Resend" : "Transmit")} as {_callsign}?\n\n{command}{(note is null ? "" : $"\n\n{note}")}", "HFLink TX confirmation",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private async Task<bool> SubmitAsync(string command, string to, string body, HfMessageFormat format,
        string? ackPeer = null, string? deliveryId = null)
    {
        if (NativeReady)
        {
            int? speed = deliveryId is null || _settings.Station is not { } station ? null : CommandTransmitSpeed(station, to);
            if (!CanSendNative || !ConfirmTransmission(command, note: speed is { } value ? $"JS8 speed: {HfJs8SettingsDialog.SpeedName(value)}" : null) ||
                !CanSendNative || deliveryId is not null && (!CommandLinkReady(to) ||
                    _settings.Station is not { } active || CommandTransmitSpeed(active, to) != speed)) return false;
            await SubmitNativeMessageAsync(command, to, body, format, ackPeer, deliveryId: deliveryId, commandSpeed: speed);
            return true;
        }
        if (_txHalted || _sending || _radioChecking || _client is not { } client || _lifetime is null || _callsign.Length == 0) return false;
        _sending = true;
        SetActions();
        try
        {
            if (!ConfirmTransmission(command)) return false;
            if (_txHalted || !ReferenceEquals(client, _client) || _lifetime is null) throw new IOException("JS8Call stopped or disconnected during confirmation.");
            var stop = _lifetime.Token;
            await _store.SubmitJs8Async(_callsign, to, body, format, () => client.RequestAsync("TX.SEND_MESSAGE", command, stop),
                dialHz: _settings.Station?.DialHz, ackPeer: ackPeer);
            SetStatus("Submitted to the modem for transmission.");
            return true;
        }
        finally
        {
            _sending = false;
            if (!IsDisposed) { EndOutgoing(); MarkRowsDirty(MessageTab(format), _contacts); SetActions(); }
        }
    }

    private Task ToggleRepeatBroadcastAsync()
    {
        if (_broadcastTimer.Enabled)
        {
            DisarmSchedule(_broadcastTimer);
            SetActions();
            SetStatus("Broadcast repeat stopped. Use Stop TX to halt a transmission already queued.");
            return Task.CompletedTask;
        }
        if (_settings is not { BroadcastSchedule: { } schedule, Station: { } station } ||
            (!CanSendNative && (_client is null || _lifetime is null || _callsign.Length == 0)))
            return Task.CompletedTask;
        var client = _client;
        string command = Js8CallClient.Compose(_settings.PublicGroup, schedule.Text, publicMessage: true);
        if (MessageBox.Show(this,
            $"Repeat this broadcast as {_callsign} every {schedule.Minutes} minute(s) on {station.DialHz / 1_000_000m:0.000000} MHz?\n\n{command}\n\nThe first send is after one interval. Check the radio is tuned as shown before starting.",
            "Repeat JS8 broadcast", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes &&
            (CanSendNative || ReferenceEquals(client, _client) && !_sending && _lifetime is not null))
        {
            _broadcastTimer.Interval = (int)TimeSpan.FromMinutes(schedule.Minutes).TotalMilliseconds;
            _broadcastTimer.Start();
            SetActions();
            SetStatus($"Broadcast repeat started. First attempt in {schedule.Minutes} minute(s).");
        }
        return Task.CompletedTask;
    }

    private Task ToggleHeartbeatAsync()
    {
        if (_heartbeatTimer.Enabled)
        {
            DisarmSchedule(_heartbeatTimer);
            SetActions();
            SetStatus("Heartbeats stopped.");
            return Task.CompletedTask;
        }
        if (_settings.Station is not { } station || (!CanSendNative && (_client is null || _callsign.Length == 0)))
            return Task.CompletedTask;
        var client = _client;
        string command = Js8CallClient.ComposeHeartbeat(_callsign, station.Grid);
        string prompt = $"Send {command} every {_settings.HeartbeatMinutes} minute(s) on {station.DialHz / 1_000_000m:0.000000} MHz?\n\nThe first attempt is after one interval.";
        if (MessageBox.Show(this, prompt, "JS8 heartbeat", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes && (CanSendNative || client is not null && ReferenceEquals(client, _client) && !_sending))
        {
            _heartbeatTimer.Interval = (int)TimeSpan.FromMinutes(_settings.HeartbeatMinutes).TotalMilliseconds;
            _heartbeatTimer.Start();
            SetActions();
            SetStatus($"Heartbeats started. First attempt in {_settings.HeartbeatMinutes} minute(s).");
        }
        return Task.CompletedTask;
    }

    private void DisarmSchedule(System.Windows.Forms.Timer timer)
    {
        timer.Stop();
        if (_queueProbe is { } probe && probe.Timer == timer) probe.Cancel();
    }

    private void StopSchedules()
    {
        DisarmSchedule(_broadcastTimer);
        DisarmSchedule(_heartbeatTimer);
        _queueProbe?.Cancel();
    }

    private Task RepeatBroadcastAsync()
    {
        if (_settings.BroadcastSchedule is not { } schedule) return Task.CompletedTask;
        string group = _settings.PublicGroup;
        string command = Js8CallClient.Compose(group, schedule.Text, publicMessage: true);
        if (NativeReady)
            return CanSendNative ? RunNativeScheduledAsync(command, group, schedule.Text) : Task.CompletedTask;
        return SendWhenIdleAsync(_broadcastTimer, "Scheduled broadcast", (client, token) =>
            _store.SubmitJs8Async(_callsign, group, schedule.Text, HfMessageFormat.Js8Public,
                () => client.RequestAsync("TX.SEND_MESSAGE", command, token), scheduled: true));
    }

    private async Task SendCqAsync()
    {
        if (_settings.Station is not { } station || _activity.Text != "RX") return;
        const string group = "@ALLCALL";
        string body = Js8CallClient.ComposeCq(station.Grid);
        await SubmitAsync($"{group} {body}", group, body, HfMessageFormat.Js8Public);
    }

    private Task SendHeartbeatAsync() => SubmitHeartbeatAsync(_heartbeatTimer);

    private Task SendHeartbeatNowAsync() => SubmitHeartbeatAsync(null);

    private Task SubmitHeartbeatAsync(System.Windows.Forms.Timer? timer)
    {
        if (timer?.Enabled == false || _settings.Station is not { } station || _callsign.Length == 0)
            return Task.CompletedTask;
        string command = Js8CallClient.ComposeHeartbeat(_callsign, station.Grid);
        if (NativeReady) return CanSendNative ? SendNativeAutomaticAsync(command) : Task.CompletedTask;
        return SendWhenIdleAsync(timer, "Heartbeat", (client, token) =>
            client.RequestAsync("TX.SEND_MESSAGE", command, token));
    }

    private async Task SendWhenIdleAsync(System.Windows.Forms.Timer? timer, string activity,
        Func<Js8CallClient, CancellationToken, Task> send, TabPage? refreshTab = null)
    {
        if (timer?.Enabled == false || _sending || _client is not { } client ||
            _lifetime is not { } lifetime || _callsign.Length == 0) return;
        if (_activity.Text != "RX")
        {
            SetStatus($"{activity} skipped while the modem was busy.");
            return;
        }
        _sending = true;
        SetActions();
        var request = new QueueProbe(client.ReserveRequestId(),
            new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously), timer);
        _queueProbe = request;
        try
        {
            int depth = await QueryTransmitQueueAsync(client, request, lifetime.Token);
            if (request.Cancelled || timer?.Enabled == false || !ReferenceEquals(client, _client) || !ReferenceEquals(lifetime, _lifetime)) return;
            if (depth != 0 || _activity.Text != "RX")
            {
                SetStatus($"{activity} skipped while the modem was busy.");
                return;
            }
            await send(client, lifetime.Token);
            SetStatus($"{activity} submitted to the modem.");
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && !request.Cancelled && timer?.Enabled != false)
                SetStatus($"{activity} could not be confirmed. Check the modem status.");
        }
        catch (Exception error) when (error is IOException or SocketException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            SetStatus($"{activity} could not be confirmed. {error.Message}");
        }
        finally
        {
            _queueProbe = null;
            _sending = false;
            if (!IsDisposed) { MarkRowsDirty(refreshTab ?? _chat); SetActions(); }
        }
    }

    private static async Task<int> QueryTransmitQueueAsync(Js8CallClient client, QueueProbe request, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        await client.RequestAsync("TX.GET_QUEUE_DEPTH", "", deadline.Token, requestId: request.Id);
        return await request.Response.Task.WaitAsync(deadline.Token);
    }

    private async Task ConfigureAsync()
    {
        if (_radioChecking || _sending || _activity.Text == "TX active")
        { SetStatus("Wait for the current radio operation before changing HFLink settings."); return; }
        if (_broadcastTimer.Enabled || _heartbeatTimer.Enabled)
        {
            StopSchedules();
            SetActions();
            SetStatus("Scheduled transmissions stopped while editing station settings.");
        }
        _rxCalibration = null;
        SetAutoRxAction();
        using var dialog = new HfJs8SettingsDialog(_settings,
            _store.Messages(1, LegacyFormats).Count > 0 ? ShowLegacyHistory : null, ReplyToCq);
        bool wasReplyingToCq = ReplyToCq;
        ReplyToCq = false;
        DialogResult result;
        _settingsDialogOpen = true;
        try { result = dialog.ShowDialog(this); }
        finally { _settingsDialogOpen = false; }
        if (result != DialogResult.OK)
        {
            ReplyToCq = wasReplyingToCq && NativeReady && !_txHalted;
            return;
        }
        if (_radioChecking || _sending || _activity.Text == "TX active")
        { SetStatus("Wait for the current radio operation before changing HFLink settings."); return; }
        // Commit the accepted settings before waiting for the receive worker to stop.
        try { _store.SaveJs8Settings(dialog.Settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            ReplyToCq = wasReplyingToCq && NativeReady && !_txHalted;
            SetStatus($"Could not save HFLink settings. {error.Message}");
            return;
        }
        Enabled = false;
        try { await StopAsync(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            OperationCanceledException or TimeoutException or Win32Exception or Microsoft.Data.Sqlite.SqliteException)
        {
            SetStatus($"HFLink settings saved. Restart Command to apply them. {error.Message}");
            return;
        }
        finally { if (!IsDisposed) Enabled = true; }
        if (IsDisposed) return;
        _settings = dialog.Settings;
        RefreshBandSelection();
        MarkRowsDirty(_stats);
        ReplyToCq = dialog.ReplyToCq && !_txHalted;
        _lab?.SetStation(_settings.Station);
        RestoreTxAudioLevel();
        _relayMessageId = null;
        EnterView();
        SetActions();
    }

    private async Task LabTransmitAsync(Js8StationSettings station, string wav, int mode, int frames,
        Action<string> report, CancellationToken stop)
    {
        if (!_connectAllowed || _txHalted || _radioChecking || _settings.Station != station || _nativeTx is not null || _sending || _activity.Text == "TX active")
            throw new InvalidOperationException("Wait for an idle modem and check the station settings before transmitting.");
        bool restart = _modem.IsRunning;
        bool paused = false;
        _sending = true;
        SetActions();
        try
        {
            if (restart)
            {
                if (_client is not { } client || _activity.Text != "RX")
                    throw new InvalidOperationException("Wait for the managed JS8Call modem to finish connecting.");
                var probe = new QueueProbe(client.ReserveRequestId(),
                    new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously), null);
                _queueProbe = probe;
                try
                {
                    if (await QueryTransmitQueueAsync(client, probe, stop) != 0 || probe.Cancelled ||
                        !ReferenceEquals(client, _client) || _activity.Text != "RX")
                        throw new InvalidOperationException("Wait for the managed JS8Call transmit queue to clear.");
                }
                finally { _queueProbe = null; }
                StopSchedules();
                report("Pausing the managed JS8Call modem so HF Lab can use the radio.");
                await StopManagedModemAsync();
                paused = true;
            }
            stop.ThrowIfCancellationRequested();
            var external = System.Diagnostics.Process.GetProcessesByName("JS8Call");
            try
            {
                if (external.Length > 0) throw new InvalidOperationException("Close the other JS8Call instance before using HF Lab TX.");
            }
            finally { foreach (var process in external) process.Dispose(); }

            _activity.Text = "HF Lab TX";
            await Js8LabTransmitter.PlayAsync(station, wav, mode, frames, report, stop);
        }
        catch (HfCatReleaseException error)
        {
            HaltAfterUnconfirmedCatReceive(error);
            throw;
        }
        finally
        {
            _sending = false;
            if (!IsDisposed)
            {
                if (_activity.Text == "HF Lab TX") _activity.Text = "";
                if (paused)
                {
                    if (_leaving) _resumeManagedAfterLab = true;
                    else StartNativeModem();
                }
                SetActions();
            }
        }
    }

    private async Task StopTransmissionAsync(bool watchdog = false)
    {
        if (_haltInProgress) return;
        _txHalted = _haltInProgress = true;
        _managedPttWatchdog.Stop();
        StopSchedules();
        SetActions();
        SetStatus("Stopping TX and closing the modem…");
        try
        {
            await StopNativeModemAsync();
            if (_lab?.IsTransmitting == true) await _lab.StopAsync();
            if (_client is { } client)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                try { await client.RequestAsync("RIG.TX_HALT", "", deadline.Token); }
                catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or InvalidOperationException) { }
            }
            await StopManagedModemAsync(emergency: true);
            _activity.Text = "Stopped";
            SetStatus(_catRxUnconfirmed ? "CAT did not confirm RX. Stop transmission at the radio before resuming HFLink." : watchdog
                ? "PTT timeout. The modem was closed. Verify the radio is back in RX before resuming."
                : "Modem stopped. Verify the radio is back in RX before resuming.");
        }
        catch (Exception error) when (error is IOException or SocketException or InvalidOperationException or Win32Exception or
            TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            SetStatus($"Modem shutdown failed. Switch the radio off. {error.Message}");
        }
        finally
        {
            _haltInProgress = false;
            SetActions();
        }
    }

    internal void SetViewLayout(string backText, bool split)
    {
        _back.Text = backText;
        _splitLayout = split;
        UpdateWorkspaceSizing();
    }

    private void UpdateWorkspaceSizing()
    {
        // Keep radio controls and a usable message composer in a narrow HFLink pane.
        bool narrow = _splitLayout && Width < 730;
        _receiveStatistics.Visible = _showWaterfall && !narrow;
        _waterfallArea.ColumnStyles[1].SizeType = narrow ? SizeType.Absolute : SizeType.Percent;
        _waterfallArea.ColumnStyles[1].Width = narrow ? _rxAudio.Width + 16 : 50;
        _waterfallRow.Height = _showWaterfall
            ? _splitLayout ? Math.Clamp(Height / 3, 165, WaterfallHeight) : WaterfallHeight : 0;
        int draftWidth = _splitLayout ? Math.Clamp(Width - 230, 120, 400) : 400;
        _draft.Width = _broadcastDraft.Width = draftWidth;
        _status.MaximumSize = _splitLayout ? new Size(Math.Max(120, Width - 36), 0) : Size.Empty;
    }

    private void RefreshBandSelection()
    {
        int? hz = _settings.Station?.DialHz;
        var preset = HfJs8SettingsDialog.BandPresets.FirstOrDefault(band => band.Hz == hz);
        string label = hz is { } frequency ? $"Custom · {frequency / 1_000_000m:0.000###} MHz" : "JS8 band";
        if (_band.Items[0] is string previous && (preset is not null || previous != label))
            _band.Items.RemoveAt(0);
        if (preset is null && _band.Items[0] is not string)
            _band.Items.Insert(0, label);
        _band.SelectedIndex = preset is null ? 0 : _band.Items.IndexOf(preset);
    }

    private async Task SetDialAsync(int hz)
    {
        if (_settings.Station is not { } station || station.DialHz == hz || _sending || _radioChecking || _haltInProgress ||
            _nativeTx is not null || _activity.Text == "TX active" || _lab?.IsTransmitting == true) return;

        bool cqWasEnabled = ReplyToCq;
        ReplyToCq = false;
        StopSchedules();
        ClearNativeAcknowledgements();
        ClearCommandLinks();
        var nextStation = station with { DialHz = hz };
        bool nativeCat = _connectAllowed && _client is null &&
            station.CatRadio is Js8CatRadio.IcomIc7610 or Js8CatRadio.Hamlib;
        bool dialConfirmed = false;
        if (nativeCat && !_txHalted)
        {
            _sending = true;
            SetActions();
            try
            {
                await StopNativeModemAsync();
                if (_txHalted || IsDisposed) return;
                await TuneNativeDialAsync(nextStation);
                if (IsDisposed) return;
                dialConfirmed = true;
            }
            finally { _sending = false; SetActions(); }
        }

        var changed = _settings with { Station = nextStation };
        _store.SaveJs8Settings(changed);
        _settings = changed;
        _receiveStatistics.Reset(station.Speed, station.MultiDecode);
        _lab?.SetDial(hz);
        if (nativeCat)
        {
            if (!_txHalted) StartNativeModem(dialAlreadyConfirmed: dialConfirmed);
            else SetStatus("Band saved. Resume the modem to tune the radio.");
            SetActions();
            return;
        }
        SetActions();
        if (_client is { } client && _lifetime is { } lifetime && _callsign.Length > 0)
            await client.RequestAsync("RIG.SET_FREQ", "", lifetime.Token, dialHz: hz);
        string dialStatus = station.CatPort.Length > 0 && _client is not null
            ? $"CAT dial change requested. Confirm {hz / 1_000_000m:0.000000} MHz on the radio."
            : $"HFLink dial saved. Set the radio to {hz / 1_000_000m:0.000000} MHz.";
        SetStatus(cqWasEnabled ? $"{dialStatus} CQ auto-reply turned off." : dialStatus);
        SetActions();
    }

    private async Task InstallJs8Async()
    {
        if (_installerDownload is not null) return;
        _js8Installed = Js8CallPrerequisite.IsInstalled();
        SetActions();
        if (_js8Installed || _callsign.Length > 0) return;
        if (MessageBox.Show(this, $"Download the official JS8Call {Js8CallPrerequisite.Version} installer and open Windows Setup?",
            "Install JS8Call", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;

        using var stop = new CancellationTokenSource();
        _installerDownload = stop;
        _installJs8.Text = "Downloading JS8Call…";
        SetActions();
        string? path = null;
        DirectoryInfo? staging = null;
        try
        {
            staging = Directory.CreateTempSubdirectory("meshcore-js8call-");
            path = Path.Combine(staging.FullName, Js8CallPrerequisite.FileName);
            await Js8CallPrerequisite.DownloadAsync(path, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (_callsign.Length > 0 || Js8CallPrerequisite.IsInstalled()) return;
            using var setup = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = staging.FullName })
                ?? throw new IOException("Windows could not open the JS8Call installer.");
            _installJs8.Text = "JS8Call setup open";
            await setup.WaitForExitAsync();
            if (IsDisposed) return;
            if (Js8CallPrerequisite.IsInstalled()) EnterView();
            else SetStatus("JS8Call setup finished. Use Install JS8Call to try again.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            if (!IsDisposed && !stop.IsCancellationRequested)
                MessageBox.Show(this, error is OperationCanceledException ? "The JS8Call download timed out. Try again." : error.Message,
                    "JS8Call setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _installerDownload = null;
            try
            {
                if (path is not null) File.Delete(path);
                staging?.Delete();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (!IsDisposed)
            {
                _js8Installed = Js8CallPrerequisite.IsInstalled();
                _installJs8.Text = "Install JS8Call…";
                SetActions();
            }
        }
    }

    public void SelectMessage(HfMessage message, bool clearFilter)
    {
        bool isPublic = message.Format == HfMessageFormat.Js8Public;
        _tabs.SelectedTab = isPublic ? _chat : _inbox;
        if (isPublic && clearFilter) _chatSearch.Clear();
        RefreshVisibleRows();
        if (isPublic) _chatRows.SelectItem(message.Id);
        else
        {
            _inboxRows.SelectItem(message.Id);
            if (_inboxRows.SelectedItem?.Id == message.Id) ReadSelectedInboxMessage();
        }
    }

    internal void OpenUnreadInbox()
    {
        if (_unread.Latest is { } latest) SelectMessage(latest, clearFilter: true);
        else _tabs.SelectedTab = _inbox;
        _inboxRows.Focus();
    }

    private void ReadSelectedInboxMessage()
    {
        if (_inboxRows.UpdatingItems || _inboxRows.SelectedItem is not { Unread: true } selected) return;
        try
        {
            _store.MarkJs8Read(selected);
            RefreshUnread();
            MarkRowsDirty(_inbox);
            RefreshVisibleRows();
        }
        catch (Microsoft.Data.Sqlite.SqliteException error) { SetStatus($"Could not mark the message as read. {error.Message}"); }
    }

    private void RefreshUnread()
    {
        _unread = _store.Js8Unread();
        bool unread = _unread.Latest is { };
        if (_unread.Latest is { } latest)
        {
            string messages = _unread.Count == 1 ? "New message" : $"{_unread.Count} new messages";
            _inboxAlert.Text = $"{messages} in HFLink · From {latest.From}";
            PaintInboxAlert(dim: false);
        }
        _inboxAlert.Visible = unread;
        _alertPulse.Enabled = unread && Visible && !SystemInformation.HighContrast && SystemInformation.IsMenuAnimationEnabled;
        _unreadChanged?.Invoke(_unread);
    }

    private void PaintInboxAlert(bool dim)
    {
        if (SystemInformation.HighContrast) return;
        _inboxAlert.BackColor = dim ? Color.FromArgb(93, 26, 41) : Color.FromArgb(146, 37, 50);
        _inboxAlert.ForeColor = Color.White;
        _inboxAlert.FlatAppearance.BorderColor = Color.FromArgb(248, 115, 127);
    }

    private void ComposeTo(string callsign)
    {
        _tabs.SelectedTab = _inbox;
        _destination.Text = callsign;
        _draft.Focus();
    }

    private string? InboxReplyDestination()
    {
        if (_inboxRows.SelectedItem is not { } message) return null;
        string otherStation = message.Incoming ? message.From : message.To;
        return Js8CallClient.TryCall(otherStation, out string callsign) ? callsign : null;
    }

    private void RefreshInboxSelection()
    {
        _inboxBody.Text = _inboxRows.SelectedItem?.Text ?? "";
        _reply.Enabled = InboxReplyDestination() is not null;
    }

    private void SetActions()
    {
        if (IsDisposed) return;
        _checkRadio.Enabled = CanCheckRadio;
        _tuneAntenna.Visible = HasAntennaTunerControl;
        _tuneAntenna.Enabled = CanTuneAntenna;
        _installJs8.Visible = false;
        _installJs8.Enabled = _installerDownload is null;
        bool available = CanSendNative || !_txHalted && !_sending && !_radioChecking && _client is not null && _callsign.Length != 0;
        _stopTx.Enabled = !_haltInProgress && (_lab?.IsTransmitting == true || NativeReady || _nativeTx is not null || _modem.IsRunning || _client is not null);
        _resumeModem.Visible = _txHalted;
        _resumeModem.Enabled = !_haltInProgress && !_modem.IsRunning;
        _lab?.SetTransmitInhibited(_txHalted || _nativeTx is not null || _sending);
        _txAudio.Enabled = _settings.Station is not null && !_sending && _nativeTx is null && _lab?.IsTransmitting != true;
        SetAutoRxAction();
        _band.Enabled = _settings.Station is not null && !_sending && !_radioChecking && _nativeTx is null &&
            _activity.Text != "TX active" && _lab?.IsTransmitting != true;
        bool inbox = _tabs.SelectedTab == _inbox;
        bool publicChat = _tabs.SelectedTab == _chat;
        bool relay = available && _settings.Relay.Length > 0 && _settings.Relay != _callsign;
        _target.Visible = inbox || publicChat;
        bool commandDestination = Js8CallClient.TryCall(_destination.Text, out string call) && _commandContacts.Contains(call);
        bool commandReady = commandDestination && CommandLinkReady(call);
        _target.Text = publicChat ? $"To {_settings.PublicGroup}" : commandReady ? "To (Command ready)" :
            commandDestination ? "To (Command)" : "To";
        _checkCommandLink.Visible = _sendConfirmed.Visible = inbox && commandDestination;
        _checkCommandLink.Enabled = CanSendNative && commandDestination && call != _callsign;
        _sendConfirmed.Enabled = CanSendNative && commandReady && _draft.Text.Trim().Length > 0;
        _sendConfirmed.Text = commandReady && _settings.Station is { } commandStation && commandStation.AutoCommandSpeed
            ? $"Send confirmed ({HfJs8SettingsDialog.SpeedName(CommandTransmitSpeed(commandStation, call))})…"
            : "Send confirmed…";
        _send.Text = inbox && commandDestination ? "Send standard JS8…" : "Send direct…";
        _repeatBroadcast.Enabled = _broadcastTimer.Enabled || available && _settings.BroadcastSchedule is not null;
        _repeatBroadcast.Text = _broadcastTimer.Enabled ? "Stop repeat" : "Start repeat…";
        _heartbeatButton.Enabled = _heartbeatTimer.Enabled || available && _settings.Station is not null;
        _heartbeatButton.Text = _heartbeatTimer.Enabled ? "Stop heartbeat" : "Start heartbeat…";
        _cq.Enabled = _heartbeatNow.Enabled = available && _settings.Station is not null && _activity.Text == "RX";
        _repeatStatus.Visible = _broadcastTimer.Enabled || _heartbeatTimer.Enabled;
        _repeatStatus.Text = string.Join(" · ", new[] {
            _broadcastTimer.Enabled ? $"Broadcast repeat on ({_settings.BroadcastSchedule?.Minutes} min)" : null,
            _heartbeatTimer.Enabled ? $"Heartbeat on ({_settings.HeartbeatMinutes} min)" : null
        }.OfType<string>());
        _destination.Visible = inbox;
        _draft.Visible = _send.Visible = _leaveAtRelay.Visible = inbox;
        _broadcastDraft.Visible = _broadcast.Visible = publicChat;
        _send.Enabled = available && inbox;
        _broadcast.Enabled = available && publicChat;
        _leaveAtRelay.Enabled = relay && inbox;
        _checkRelay.Enabled = relay;
        _retrieve.Enabled = relay && _relayMessageId.HasValue;
    }

    private void SetStatus(string text) { if (!IsDisposed) _status.Text = text; }

    private TabPage MessageTab(HfMessageFormat format) => format is HfMessageFormat.Js8Public or HfMessageFormat.Js8CqReply ? _chat : _inbox;

    private void MarkRowsDirty(params TabPage[] tabs)
    {
        _dirtyTabs.UnionWith(tabs);
        if (tabs.Contains(_inbox)) _dirtyTabs.Add(_chat);
        if (tabs.Contains(_inbox) || tabs.Contains(_contacts)) _dirtyTabs.Add(_stats);
        if (Visible && _tabs.SelectedTab is { } selected && _dirtyTabs.Contains(selected) && !_rowRefresh.Enabled)
            _rowRefresh.Start();
    }

    private void RefreshVisibleRows()
    {
        if (!Visible || _tabs.SelectedTab is not { } tab || !_dirtyTabs.Remove(tab)) return;
        try
        {
            if (tab == _inbox)
            {
                _inboxRows.SetItems(_store.Js8InboxMessages());
                RefreshInboxSelection();
            }
            else if (tab == _chat) RefreshChatRows();
            else if (tab == _contacts) RefreshContactRows();
            else if (tab == _stats)
            {
                string? call = _settings.Station?.Callsign;
                _contactStats.Refresh(call, _store.Js8InboxMessages(), Js8HeardStations(), _store.Js8HeartbeatReplies(call));
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            _dirtyTabs.Add(tab);
            SetStatus($"Could not load HFLink history. {error.Message}");
        }
    }

    private void RefreshChatRows()
    {
        string query = _chatSearch.Text.Trim();
        var activity = Js8BandTransmissions.Assemble(_store.LoadJs8BandActivity(query.Length == 0 ? _bandRowsToShow : -1));
        var byTime = activity.ToLookup(row => row.Time.ToUnixTimeSeconds());
        var matched = new HashSet<Js8BandDecode>();
        var messages = _store.Js8ChatMessages().Select(message =>
        {
            var decode = message.Incoming ? byTime[message.Created.ToUnixTimeSeconds()].FirstOrDefault(row =>
                row.Text.StartsWith(message.From + ":", StringComparison.OrdinalIgnoreCase) &&
                row.Text.Contains(message.Text, StringComparison.OrdinalIgnoreCase)) : null;
            if (decode is not null) matched.Add(decode);
            return new ChatRow(decode, message);
        }).ToArray();
        var rows = messages.Concat(activity.Where(row => !matched.Contains(row)).Select(row => new ChatRow(row, null)))
            .Where(row => (!_hideHeartbeats || row.Message is not null || !Heartbeat.IsMatch(row.Text)) &&
                (query.Length == 0 || row.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(row => row.Time);
        _chatRows.SetItems((query.Length == 0 ? rows : rows.Take(_bandRowsToShow)).ToArray());
    }

    internal void SaveCommandContact(string callsign, bool enabled)
    {
        try
        {
            _store.SetJs8CommandContact(callsign, enabled);
            _commandContacts = _store.Js8CommandContacts();
            SetStatus(enabled ? $"{callsign} marked as a Command contact." : $"{callsign} marked as a JS8Call contact.");
            SetActions();
        }
        catch (Microsoft.Data.Sqlite.SqliteException error) { SetStatus(error.Message); }
    }

    private HfHeardStation[] Js8HeardStations() =>
        _store.HeardStations(simulated: false).Where(station => station.LastFormat == HfMessageFormat.Js8Direct).ToArray();

    private void RefreshContactRows()
    {
        var stations = Js8HeardStations();
        string query = _contactSearch.Text.Trim();
        string? selected = _contactRows.SelectedItem?.Station.Callsign;
        var matches = stations.Where(station => query.Length == 0 ||
            station.Callsign.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            station.Grid.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _contactRows.SetItems(matches.Select(station => new ContactRow(station,
            _snr.TryGetValue(station.Callsign, out int snr) ? snr : null)).ToArray());
        if (selected is not null && !matches.Any(station => station.Callsign == selected))
        {
            _contactRows.CurrentCell = null;
            _contactMap?.FocusContact(null);
        }
        _contactMap?.SetContacts(stations);
        RefreshContactLink();
    }

    private static HfVirtualGrid<HfMessage> MessageGrid() => new(message => message.Id,
        ("Time", message => message.Created.ToLocalTime().ToString("g")), ("From", message => message.From), ("To", message => message.To),
        ("Status", MessageStatus), ("Message", message => message.Text), ("Speed", message => DecodeSpeedLabel(message.Js8DecodeSpeed)));

    private static string DecodeSpeedLabel(int? speed) =>
        speed is 0 or 1 or 2 or 4 or 8 ? HfJs8SettingsDialog.SpeedName(speed.Value) : "—";

    private static string MessageStatus(HfMessage message) => message switch
    {
        { Incoming: false, Format: HfMessageFormat.Js8Direct, Status: HfStatus.Delivered } => "Sent and Received",
        { Incoming: false, Format: HfMessageFormat.Js8Direct, Status: HfStatus.Submitted, Js8HeartbeatRetried: true } => "Awaiting ACK · HB retry",
        { Incoming: false, Format: HfMessageFormat.Js8Direct, Status: HfStatus.Submitted } => "Awaiting ACK",
        { Status: HfStatus.Submitted } => "Submitted to JS8Call",
        { Unread: true } => "Unread",
        { Simulated: true } => $"Simulation · {message.Status}",
        _ => message.Status.ToString()
    };

    private static void AddGrid(Control container, DataGridView grid, Control? actions = null)
    {
        container.Controls.Add(grid);
        if (actions is null) return;
        actions.Dock = DockStyle.Bottom;
        container.Controls.Add(actions);
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        row.Controls.AddRange(controls);
        return row;
    }

    private void ShowMessageReader(string text, string details)
    {
        using var reader = CreateMessageReader(text, details);
        reader.ShowDialog(this);
    }

    internal Form CreateMessageReader(string text, string details)
    {
        var reader = new Form
        {
            Text = "HFLink message", Font = Font, AutoScaleMode = AutoScaleMode.Font,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(720, 360),
            MinimumSize = new Size(420, 260), ShowInTaskbar = false
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var body = new TextBox
        {
            Name = "hfLinkMessageReaderBody", AccessibleName = "Full message", Dock = DockStyle.Fill,
            Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, Text = text
        };
        var close = new HfLinkTheme.ActionButton
        {
            Text = "Close", AutoSize = true, Anchor = AnchorStyles.Right, DialogResult = DialogResult.Cancel
        };
        layout.Controls.Add(new Label { Text = details, AutoSize = true }, 0, 0);
        layout.Controls.Add(body, 0, 1);
        layout.Controls.Add(close, 0, 2);
        reader.Controls.Add(layout);
        reader.CancelButton = close;
        reader.ActiveControl = body;
        body.Select(0, 0);
        HfLinkTheme.Apply(reader);
        return reader;
    }

    private void ShowLegacyHistory(IWin32Window owner)
    {
        using var archive = new Form { Text = "Legacy HFLink message archive", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(850, 420), MinimumSize = new Size(560, 300), Font = Font };
        var grid = MessageGrid();
        void LoadRows() => grid.SetItems(_store.Messages(-1, LegacyFormats));
        LoadRows();
        AddGrid(archive, grid, Row(DeleteButton(grid, archive, LoadRows)));
        HfLinkTheme.Apply(archive);
        archive.ShowDialog(owner);
    }

    private Button DeleteButton(HfVirtualGrid<HfMessage> grid, IWin32Window? owner = null, Action? refresh = null) => Button("Delete message…", () =>
    {
        if (grid.SelectedItem is { } message && ConfirmDelete(message, owner ?? this))
        {
            if (refresh is not null) refresh();
            else
            {
                MarkRowsDirty(MessageTab(message.Format));
                RefreshVisibleRows();
            }
        }
        return Task.CompletedTask;
    });

    private bool ConfirmDelete(HfMessage message, IWin32Window owner, bool publicBroadcast = false)
    {
        string prompt = publicBroadcast ? "Delete this saved broadcast? The band decode can still appear in Chat." :
            "Delete this message from HFLink on this PC?";
        if (MessageBox.Show(owner, prompt, "Delete HFLink message",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        _store.DeleteMessage(message);
        if (message.Unread) RefreshUnread();
        return true;
    }

    private Button Button(string text, Func<Task> action, bool primary = false)
    {
        var button = new HfLinkTheme.ActionButton { Text = text, AutoSize = true, Primary = primary };
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or
                SocketException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException or
                System.Runtime.InteropServices.COMException or UnauthorizedAccessException or TimeoutException or Win32Exception or JsonException) { SetStatus(error.Message); }
        };
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopSchedules();
            _broadcastTimer.Dispose();
            _heartbeatTimer.Dispose();
            _rowRefresh.Dispose();
            _alertPulse.Dispose();
            _managedPttWatchdog.Dispose();
            _nativeAckTimer.Dispose();
            _nativeTxStop?.Cancel();
            _nativeRxStop?.Cancel();
            _installerDownload?.Cancel();
            _lifetime?.Cancel();
        }
        base.Dispose(disposing);
    }
}
