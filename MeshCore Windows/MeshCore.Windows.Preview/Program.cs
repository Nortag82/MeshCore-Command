using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using MeshCore.Windows.Core;
using MeshCore.Windows.Bluetooth;
using System.Net;
using System.Text.Json;
using System.Text;

namespace MeshCore.Windows.Preview;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        if (Environment.GetCommandLineArgs().Contains("--verify-mercury"))
        {
            try { BundledMercury.VerifyPackageAsync().GetAwaiter().GetResult(); }
            catch { Environment.ExitCode = 1; }
            return;
        }
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--audit-credential-conflicts"))
        {
            try
            {
                CredentialNamespaceMigration.EnsureNoConflicts(new WindowsBackupCredentials(), new WindowsBackupCredentials(native: true));
                Console.WriteLine("No conflicting native credentials were found; no credentials were changed.");
            }
            catch (Exception error) { Console.Error.WriteLine("Credential preflight failed: " + error.GetType().Name); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--serial-ports-test"))
        {
            try
            {
                string[] raw = UsbGps.Ports();
                var described = SerialPortDescriptions.ListAsync().GetAwaiter().GetResult();
                if (raw.Length != described.Length || raw.Any(port => !described.Any(item => item.port.Equals(port, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidDataException("Serial port descriptions omitted an available port.");
                Console.WriteLine($"Serial port enumeration succeeded ({described.Length} ports).");
            }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--wifi-reconnect-test"))
        {
            try
            {
                string address = args.FirstOrDefault(value => value.StartsWith("--ip=", StringComparison.Ordinal))?[5..] ?? throw new ArgumentException("Supply the test radio IP.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var board = WifiBoard.ConnectAsync(IPAddress.Parse(address), cancellationToken: deadline.Token).GetAwaiter().GetResult();
                var sessions = new BoardSessions();
                try
                {
                    sessions.AddAsync("hardware-test", board, deadline.Token).GetAwaiter().GetResult();
                    _ = CompanionDiagnostics.ReadBatteryMillivoltsAsync(board, TimeSpan.FromSeconds(10), deadline.Token).GetAwaiter().GetResult();
                    board.RequestReconnect();
                    while (board.Connected) Task.Delay(50, deadline.Token).GetAwaiter().GetResult();
                    while (!board.Connected) Task.Delay(100, deadline.Token).GetAwaiter().GetResult();
                    _ = CompanionDiagnostics.ReadBatteryMillivoltsAsync(board, TimeSpan.FromSeconds(10), deadline.Token).GetAwaiter().GetResult();
                    Console.WriteLine("Spare radio reconnected with the same identity and responded to a fresh battery request.");
                }
                finally { sessions.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            catch (Exception error) { Console.Error.WriteLine("Reconnect test failed: " + error.GetType().Name); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--verify-firmware"))
        {
            try {
                string firmware = Path.Combine(AppContext.BaseDirectory, "firmware");
                foreach (string target in FirmwareCatalog.SupportedTargets) _ = FirmwareCatalog.Verify(firmware, target);
                _ = FirmwareCatalog.ReadDetectorUf2(firmware);
            }
            catch (Exception error) { Console.Error.WriteLine("Firmware verification failed: " + error.GetType().Name); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--wifi-link-test"))
        {
            try
            {
                string address = args.FirstOrDefault(value => value.StartsWith("--ip=", StringComparison.Ordinal))?[5..] ?? throw new ArgumentException("Supply the test radio IP.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var board = WifiBoard.ConnectAsync(IPAddress.Parse(address), cancellationToken: deadline.Token).GetAwaiter().GetResult();
                try
                {
                    _ = BoardIdentity.ReadAsync(board, TimeSpan.FromSeconds(15), deadline.Token).GetAwaiter().GetResult();
                    int battery = CompanionDiagnostics.ReadBatteryMillivoltsAsync(board, TimeSpan.FromSeconds(10), deadline.Token).GetAwaiter().GetResult();
                    Console.WriteLine($"Wi-Fi identity exchange and battery request succeeded ({battery} mV).");
                }
                finally { board.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--flash-hardware-test"))
        {
            try { RunFlashHardwareTest(args).GetAwaiter().GetResult(); }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        string? testBoardName = args.FirstOrDefault(value => value.StartsWith("--ble-name=", StringComparison.Ordinal))?[11..];
        if (args.Contains("--ble-pair-test") || args.Contains("--ble-link-test"))
        {
            try
            {
                if (string.IsNullOrWhiteSpace(testBoardName)) throw new ArgumentException("Specify the exact test board name with --ble-name.");
                var matches = WindowsBleTransport.ScanAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult().Where(d => d.Name.Equals(testBoardName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1) throw new IOException("Expected one named test board; found " + matches.Length);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if (args.Contains("--ble-pair-test"))
                {
                    Console.WriteLine("Waiting for PIN on standard input.");
                    var digits = new char[6];
                    try { for (int i = 0; i < digits.Length; i++) digits[i] = Console.ReadKey(intercept: true).KeyChar; }
                    catch (InvalidOperationException error) { throw new IOException("PIN input is unavailable.", error); }
                    string pin = new(digits); Array.Clear(digits);
                    WindowsBleTransport.PairAsync(matches[0].Address, pin, deadline.Token).GetAwaiter().GetResult();
                    Console.WriteLine("Authenticated pairing confirmed.");
                }
                else
                {
                    var transport = WindowsBleTransport.ConnectAsync(matches[0].Address, deadline.Token).GetAwaiter().GetResult();
                    var board = new BleCompanion(transport);
                    try
                    {
                        _ = BoardIdentity.ReadAsync(board, TimeSpan.FromSeconds(15), deadline.Token).GetAwaiter().GetResult();
                        int battery = CompanionDiagnostics.ReadBatteryMillivoltsAsync(board, TimeSpan.FromSeconds(10), deadline.Token).GetAwaiter().GetResult();
                        Console.WriteLine($"Bluetooth identity exchange and battery request succeeded ({battery} mV).");
                    }
                    finally { board.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                }
            }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + " 0x" + error.HResult.ToString("X8") + ": " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--ble-pairing-test"))
        {
            try
            {
                var devices = WindowsBleTransport.ScanAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                if (string.IsNullOrWhiteSpace(testBoardName)) throw new ArgumentException("Specify the exact test board name with --ble-name.");
                var matches = devices.Where(d => d.Name.Equals(testBoardName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1) throw new IOException("Expected one named test board; found " + matches.Length);
                var state = WindowsBleTransport.PairingStatusAsync(matches[0].Address).GetAwaiter().GetResult();
                Console.WriteLine($"Test board paired: {state.Paired}; authenticated: {state.Authenticated}");
            }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + " 0x" + error.HResult.ToString("X8") + ": " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--ble-diagnostic"))
        {
            try { var scan = WindowsBleTransport.DiagnoseScanAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult(); Console.WriteLine($"Advertisements: {scan.Advertisements}; MeshCore service: {scan.WithMeshCoreService}; matching device names: {string.Join(", ", scan.MatchingNames)}"); }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + " 0x" + error.HResult.ToString("X8") + ": " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--ble-scan-test"))
        {
            try { var devices = WindowsBleTransport.ScanAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult(); Console.WriteLine($"MeshCore BLE devices found: {devices.Count}"); Environment.ExitCode = 0; }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + " 0x" + error.HResult.ToString("X8") + ": " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        ApplicationConfiguration.Initialize();
        string diagnosticsRoot = args.Contains("--native-candidate")
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeshCore Command Native Candidate Data")
            : Path.Combine(Path.GetTempPath(), "MeshCoreCommandNativePreview");
        var diagnostics = new CrashLog(Path.Combine(diagnosticsRoot, "Logs", "crashes.log"));
        void Record(string category, Exception exception) { try { diagnostics.Record(category, exception); } catch { /* Logging must not cause another crash. */ } }
        Application.ThreadException += (_, eventArgs) => {
            Record("thread", eventArgs.Exception);
            MessageBox.Show("MeshCore Command encountered an unexpected error and must close. A diagnostic entry was saved.", "MeshCore Command", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) => { if (eventArgs.ExceptionObject is Exception error) Record("unhandled", error); };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) => Record("task", eventArgs.Exception);
        if (args.Contains("--notification-test")) { Application.Run(new NotificationTest()); return; }
        if (args.Contains("--listener-retry-test"))
        {
            try
            {
                int attempts = 0;
                ProfileMigrationTest.StartListenerAsync(() => { if (++attempts < 3) throw new HttpListenerException(183); }, _ => Task.CompletedTask).GetAwaiter().GetResult();
                if (attempts != 3) throw new InvalidOperationException("Transient listener retry failed.");
                attempts = 0;
                try { ProfileMigrationTest.StartListenerAsync(() => { attempts++; throw new HttpListenerException(5); }, _ => Task.CompletedTask).GetAwaiter().GetResult(); throw new InvalidOperationException("Unexpected listener error was ignored."); }
                catch (HttpListenerException) { if (attempts != 1) throw new InvalidOperationException("Unexpected listener error was retried."); }
            }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--audit-legacy-profile")) { Application.Run(new LegacyProfileAudit()); return; }
        if (args.Contains("--audit-copied-profile"))
        {
            try
            {
                string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args.FirstOrDefault(a => a.StartsWith("--audit-root=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("Missing audit root.")));
                string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                if (!string.Equals(Path.GetDirectoryName(root), temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("mcc-real-profile-audit-", StringComparison.Ordinal)) throw new ArgumentException("Invalid audit root.");
                NativeProfile profile = NativeProfileRegistry.Open(root);
                byte[] recordsDigest = CaptureProfileDigest(profile);
                Application.Run(new PreviewWindow(false, false, true, false, null, 0, profile.WebView, profile.Data, seedHistory: false, port: profile.Port, candidate: true, expectedRecords: recordsDigest));
            }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--audit-migrate-copied-profile"))
        {
            try
            {
                string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args.FirstOrDefault(a => a.StartsWith("--audit-root=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("Missing audit root.")));
                string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                if (!string.Equals(Path.GetDirectoryName(root), temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("mcc-real-profile-audit-", StringComparison.Ordinal)) throw new ArgumentException("Invalid audit root.");
                NativeProfile source = NativeProfileRegistry.Open(root);
                string sourceWebView = Path.Combine(source.WebView, "EBWebView");
                string registry = Path.Combine(root, "candidate-copy-registry");
                using var lease = NativeInstanceLease.Acquire(registry);
                var sourceCredentials = new PreviewCredentials();
                string key = new('a', 64); sourceCredentials.Put("secure", key, "synthetic-audit-secret");
                using var startup = new NativeCandidateStartup(registry, sourceWebView, source.Data, port: source.Port, hidden: true, credentials: sourceCredentials);
                Application.Run(startup);
                NativeProfile migrated = startup.Profile ?? throw new InvalidDataException("Copied profile migration failed.");
                var credentials = new PreviewCredentials();
                Task.Run(() => NativeCredentialIsolation.EnsureWithLegacyLockAsync(registry, sourceWebView, sourceCredentials, credentials)).GetAwaiter().GetResult();
                if (credentials.Get("secure", key) != "synthetic-audit-secret") throw new InvalidDataException("Copied credential migration failed.");
                byte[] digest = CaptureProfileDigest(migrated);
                Application.Run(new PreviewWindow(false, false, true, false, null, 0, migrated.WebView, migrated.Data, seedHistory: false, port: migrated.Port, credentials: credentials, candidate: true, expectedRecords: digest));
            }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--candidate-sequence-test"))
        {
            try
            {
                string? rootArg = args.FirstOrDefault(value => value.StartsWith("--test-root=", StringComparison.Ordinal));
                string root = Path.GetFullPath(rootArg?[12..] ?? throw new ArgumentException("Missing test root."));
                string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                if (!string.Equals(Path.GetDirectoryName(root), temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("mcc-profile-integration-", StringComparison.Ordinal)) throw new ArgumentException("Invalid test root.");
                string registry = Path.Combine(root, args.Contains("--test-alter-record-digest") ? "sequence-mismatch-registry" : "sequence-registry");
                using var lease = NativeInstanceLease.Acquire(registry);
                string legacyProfile = Path.Combine(root, "original", "EBWebView");
                var sourceCredentials = new PreviewCredentials();
                string testKey = new('a', 64); sourceCredentials.Put("secure", testKey, "synthetic-sequence-secret");
                using var startup = new NativeCandidateStartup(registry, legacyProfile, Path.Combine(root, "data"), port: 19484, hidden: true, credentials: sourceCredentials);
                Application.Run(startup);
                NativeProfile profile = startup.Profile ?? throw new InvalidDataException("Candidate startup did not select a profile.");
                var isolatedCredentials = new PreviewCredentials();
                Task.Run(() => NativeCredentialIsolation.EnsureWithLegacyLockAsync(registry, legacyProfile, sourceCredentials, isolatedCredentials)).GetAwaiter().GetResult();
                if (isolatedCredentials.Get("secure", testKey) != "synthetic-sequence-secret") throw new InvalidDataException("Candidate did not isolate credentials.");
                byte[] recordsDigest = CaptureProfileDigest(profile);
                if (args.Contains("--test-alter-record-digest")) recordsDigest[0] ^= 1;
                Application.Run(new PreviewWindow(false, false, false, true, null, 0, profile.WebView, profile.Data, seedHistory: false, port: profile.Port, credentials: isolatedCredentials, candidate: true, expectedRecords: recordsDigest));
            }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--profile-integration-test")) { Application.Run(new ProfileMigrationTest()); return; }
        if (args.Contains("--native-candidate"))
        {
            string registry = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeshCore Command Native Candidate Data");
            try
            {
                using var lease = NativeInstanceLease.Acquire(registry);
                if (args.Contains("--upgrade-require-fresh")) NativeProfileRegistry.RequireUnselected(registry);
                var legacyCredentials = new WindowsBackupCredentials();
                using var startup = new NativeCandidateStartup(registry: registry, credentials: legacyCredentials);
                Application.Run(startup);
                if (startup.Profile is NativeProfile profile)
                {
                    var credentials = new WindowsBackupCredentials(native: true);
                    string legacyProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeshCore WiFi Data", "WebView", "EBWebView");
                    Task.Run(() => NativeCredentialIsolation.EnsureWithLegacyLockAsync(registry, legacyProfile, legacyCredentials, credentials)).GetAwaiter().GetResult();
                    byte[]? recordsDigest = args.Any(a => a.StartsWith("--startup-receipt=", StringComparison.Ordinal)) ? CaptureProfileDigest(profile) : null;
                    Application.Run(new PreviewWindow(true, true, false, false, null, 0, profile.WebView, profile.Data,
                        seedHistory: false, port: profile.Port, credentials: credentials, candidate: true, expectedRecords: recordsDigest));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { MessageBox.Show("MeshCore Command cannot open this profile. Another instance may be running.\n\n" + error.Message, "MeshCore Command", MessageBoxButtons.OK, MessageBoxIcon.Error); Environment.ExitCode = 1; }
            return;
        }
        string? integrationIp = args.Contains("--integration-wifi-test") ? args.FirstOrDefault(value => value.StartsWith("--ip=", StringComparison.Ordinal))?[5..] : null;
        if (args.Contains("--integration-wifi-test") && integrationIp is null) { Console.Error.WriteLine("Supply the test radio IP."); Environment.ExitCode = 1; return; }
        if (integrationIp is not null)
            foreach (string name in new[] { "mcc-native-wifi-check.txt", "mcc-native-connection-observation.json", "mcc-preview-test-error.txt" })
                try { File.Delete(Path.Combine(Path.GetTempPath(), name)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        int memorySeconds = int.TryParse(args.FirstOrDefault(value => value.StartsWith("--memory-sample-seconds=", StringComparison.Ordinal))?[24..], out int sample) ? Math.Clamp(sample, 0, 600) : 0;
        Application.Run(new PreviewWindow(args.Contains("--enable-experimental-radio"), args.Contains("--enable-experimental-flash"), args.Contains("--smoke-test"), args.Contains("--integration-test"), integrationIp, memorySeconds));
    }

    private static byte[] CaptureProfileDigest(NativeProfile profile)
    {
        using var audit = new CandidateProfileAudit(profile.WebView, profile.Port);
        Application.Run(audit);
        return audit.Digest ?? throw new IOException("The copied profile could not be verified before startup.", audit.Error);
    }

    private static async Task RunFlashHardwareTest(string[] args)
    {
        string Value(string prefix) => args.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..] ?? throw new ArgumentException("Missing hardware test argument.");
        if (!Console.IsInputRedirected) throw new InvalidOperationException("Supply test network credentials using redirected standard input.");
        string port = Value("--port="), target = Value("--target="), backup = Value("--backup=");
        string ssid = Console.ReadLine() ?? throw new InvalidOperationException("Network name was not supplied.");
        string password = Console.ReadLine() ?? throw new InvalidOperationException("Network password was not supplied.");
        FirmwareCatalog.ValidateWifiCredentials(ssid, password);
        if (!File.Exists(backup) || new FileInfo(backup).Length != 8_388_608) throw new InvalidDataException("A complete 8 MB backup is required for this test.");
        string toolPath = Path.Combine(AppContext.BaseDirectory, "espflash.exe"), firmware = Path.Combine(AppContext.BaseDirectory, "firmware");
        var tool = new EspFlashTool(toolPath);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await using var file = File.OpenRead(backup);
        string expected = Convert.ToHexString(await System.Security.Cryptography.MD5.HashDataAsync(file, deadline.Token));
        string device = await tool.RunAsync(new[] { "checksum-md5", "--port", port, "--chip", "esp32s3", "--non-interactive", "--skip-update-check", "--after", "no-reset", "0x0", "0x800000" }, TimeSpan.FromMinutes(2), deadline.Token);
        var match = System.Text.RegularExpressions.Regex.Match(device, @"(?im)^\s*0x([0-9a-f]{32})\s*$");
        if (!match.Success || !match.Groups[1].Value.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The backup does not match the selected board; no firmware was written.");
        Console.WriteLine("Verified backup matches the selected board.");
        var progress = new Progress<FlashProgress>(item => Console.WriteLine(item.Phase + ": " + item.Percent + "% — " + item.Message));
        await new EspFlashExecutor(tool).FlashAsync(firmware, target, port, UsbGps.Ports(), progress, deadline.Token);
        Console.WriteLine("Firmware verified; configuring Wi-Fi.");
        await Task.Delay(1000, deadline.Token);
        IPAddress address = await UsbWifiProvisioner.ConfigureAsync(port, ssid, password, deadline.Token);
        Console.WriteLine("Wi-Fi provisioning completed. Radio IP: " + address);
    }
}

/// <summary>Isolated UI shell used while the replacement is under development.</summary>
internal sealed class PreviewWindow : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly SplitContainer _workspace = new()
    {
        Dock = DockStyle.Fill, Size = new Size(1100, 680), SplitterWidth = 7, SplitterDistance = 600,
        Panel1MinSize = 330, Panel2MinSize = 350, Panel2Collapsed = true,
        BackColor = Color.FromArgb(54, 80, 91), AccessibleName = "MeshCore and HFLink divider"
    };
    private readonly Label _warning = new() { Dock = DockStyle.Top, Height = 36, TextAlign = ContentAlignment.MiddleCenter,
        Text = "DEVELOPMENT PREVIEW — radio connections and data migration are disabled", BackColor = Color.DarkRed, ForeColor = Color.White };
    private BoardFrameEndpoint? _server;
    private readonly string _profile;
    private readonly bool _experimentalRadio;
    private readonly bool _experimentalFlash;
    private readonly bool _smokeTest;
    private readonly bool _integrationTest;
    private readonly string? _integrationIp;
    private readonly int _memorySeconds;
    private readonly int _port;
    private readonly string _testMessage = "native-test-" + Guid.NewGuid().ToString("N")[..8];
    private readonly Dictionary<string, ICompanionBoard> _boards = new(StringComparer.Ordinal);
    private readonly BoardSessions _sessions = new();
    private BoardProfiles _profiles;
    private BoardProfiles _serialProfiles;
    private readonly Dictionary<string, BoardProfile> _connectedProfiles = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _requests = new(1, 1);
    private readonly OfflineMapStore _offlineMap = new();
    private readonly HttpClient _elevationHttp = new();
    private readonly NotifyIcon _tray = new();
    private readonly DesktopNotifications _notifications;
    private int _syntheticMessageNotification;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _connectionDiagnostics = new();
    private OfflineDownloads? _downloads;
    private bool _closing;
    private readonly ICredentialStore _credentials;
    private readonly string _dataDirectory;
    private readonly bool _seedHistory;
    private readonly bool _candidate;
    private readonly CandidateUpdater? _updater;
    private bool _updatePrompted;
    private byte[]? _pendingRestore;
    private FirmwareDialog? _firmwareDialog;
    private HfJs8View? _hfLinkView;
    private Form? _hfLinkWindow;
    private bool _hfLinkSplit, _hidingHfLink;
    private int? _hfLinkSplitDistance;
    private HfInboxUnread _hfUnread = new();
    private string? _hfLinkTestDirectory;
    private readonly string? _testReceipt, _testNonce;
    private readonly byte[]? _expectedRecords;
    private bool _startupReady;
    private bool _startupFailed;
    private bool _fullscreen;
    private FormBorderStyle _previousBorder;
    private FormWindowState _previousState;
    private Rectangle _previousBounds;

    public PreviewWindow(bool experimentalRadio, bool experimentalFlash, bool smokeTest, bool integrationTest, string? integrationIp, int memorySeconds,
        string? profileDirectory = null, string? dataDirectory = null, bool seedHistory = true, int port = 19484,
        ICredentialStore? credentials = null, bool candidate = false, byte[]? expectedRecords = null)
    {
        _profile = profileDirectory ?? Path.Combine(Path.GetTempPath(), "MeshCoreCommandNativePreview", "WebView");
        _dataDirectory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "MeshCoreCommandNativePreview", "Data");
        _seedHistory = seedHistory;
        _candidate = candidate;
        _expectedRecords = expectedRecords;
        _port = port;
        _credentials = credentials ?? new PreviewCredentials();
        _notifications = new DesktopNotifications(this, RestoreAndActivate);
        _updater = candidate ? CandidateUpdater.ForCurrentInstallation() : null;
        _experimentalRadio = experimentalRadio;
        _experimentalFlash = experimentalFlash;
        _integrationTest = integrationTest || integrationIp is not null;
        if (candidate || (integrationTest && integrationIp is null))
        {
            string[] args = Environment.GetCommandLineArgs();
            string prefix = candidate ? "--startup-receipt=" : "--test-startup-receipt=";
            string noncePrefix = candidate ? "--startup-nonce=" : "--test-startup-nonce=";
            string? path = args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
            string? nonce = args.FirstOrDefault(a => a.StartsWith(noncePrefix, StringComparison.Ordinal))?[noncePrefix.Length..];
            if ((path is null) != (nonce is null)) throw new ArgumentException("Startup receipt and nonce are both required.");
            if (path is not null)
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
                string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                if (!string.Equals(Path.GetDirectoryName(parent), temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(parent).StartsWith("mcc-startup-test-", StringComparison.Ordinal))
                    throw new ArgumentException("Invalid test startup receipt path.");
                _testReceipt = path; _testNonce = nonce;
                if (candidate && expectedRecords is null) throw new ArgumentException("A candidate startup receipt requires a profile verification digest.");
            }
        }
        _integrationIp = integrationIp;
        _memorySeconds = memorySeconds;
        _smokeTest = smokeTest || _integrationTest;
        _profiles = new BoardProfiles(Path.Combine(_dataDirectory, "boards.json"));
        _serialProfiles = new BoardProfiles(Path.Combine(_dataDirectory, "serial-boards.json"), allowSerial: true);
        if (experimentalRadio) _warning.Text = "DEVELOPMENT PREVIEW — experimental radio access enabled; your production data is not loaded";
        Text = candidate ? "MeshCore Command" : "MeshCore Command — development preview";
        Width = 1280; Height = 800; MinimumSize = new Size(800, 500);
        if (_smokeTest) { Opacity = 0; ShowInTaskbar = false; }
        _workspace.Panel1.Controls.Add(_web);
        _workspace.SplitterMoved += (_, _) =>
        {
            if (_hfLinkSplit) _hfLinkSplitDistance = _workspace.SplitterDistance;
        };
        Controls.Add(_workspace);
        if (!candidate) Controls.Add(_warning);
        Shown += async (_, _) => await InitialiseAsync();
        FormClosing += async (_, e) => {
            if (_closing) return;
            if (_firmwareDialog?.IsBusy == true) { e.Cancel = true; MessageBox.Show(this, "Wait for firmware flashing and Wi-Fi setup to finish before closing.", "Firmware operation in progress"); return; }
            e.Cancel = true; _closing = true;
            try
            {
                _notifications.Dispose(); _tray.Visible = false; _tray.Dispose();
                _updater?.Dispose();
                if (_hfLinkView is not null) await _hfLinkView.StopAsync();
                if (_hfLinkTestDirectory is not null)
                {
                    foreach (string file in Directory.GetFiles(_hfLinkTestDirectory)) File.Delete(file);
                    Directory.Delete(_hfLinkTestDirectory);
                }
                if (_server is not null) await _server.DisposeAsync();
                if (_downloads is not null) await _downloads.DisposeAsync();
                await _sessions.DisposeAsync(); _elevationHttp.Dispose();
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine("Preview shutdown: " + error.Message); }
            finally
            {
                DockHfLinkWindow(showView: false);
                Close();
            }
        };
    }

    private async Task InitialiseAsync()
    {
        try
        {
            byte[] shell = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "multi_board_shell.html"));
            string radio = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "radio.html"));
            string contactMapPath = Path.Combine(AppContext.BaseDirectory, "hflink-contacts-map.html");
            byte[]? contactMap = File.Exists(contactMapPath) ? await File.ReadAllBytesAsync(contactMapPath) : null;
            await LoadOfflineMapAsync();
            string hfDatabase = Path.Combine(_dataDirectory, "hflink-native.sqlite3");
            if (!_integrationTest && File.Exists(hfDatabase))
            {
                try { _hfUnread = new HfLink(hfDatabase).Js8Unread(); }
                catch (Microsoft.Data.Sqlite.SqliteException error) { System.Diagnostics.Debug.WriteLine(error.Message); }
            }
            // The preview uses an isolated port; a migrated candidate keeps its profile's original origin.
            _elevationHttp.DefaultRequestHeaders.UserAgent.ParseAdd("MeshCoreCommandNativePreview/1.0");
            _tray.Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "meshcore-command.ico"));
            _tray.Text = "MeshCore Command"; _tray.Visible = !_smokeTest;
            _tray.DoubleClick += (_, _) => RestoreAndActivate();
            _downloads = new OfflineDownloads(_elevationHttp, Path.Combine(_dataDirectory, "offline-maps"), _offlineMap, path => {
                Directory.CreateDirectory(_dataDirectory);
                WriteAtomicAsync(Path.Combine(_dataDirectory, "offline-map.json"), JsonSerializer.SerializeToUtf8Bytes(new { path })).GetAwaiter().GetResult();
            });
            _server = new BoardFrameEndpoint(_port, shell, radio, _credentials, _offlineMap, new ElevationService(_elevationHttp), (title, body) => {
                if (_integrationTest && _integrationIp is null && title == "MeshCore · Channel message" &&
                    body.StartsWith("From Synthetic · ", StringComparison.Ordinal))
                    Interlocked.Exchange(ref _syntheticMessageNotification, 1);
                if (!IsDisposed && IsHandleCreated) BeginInvoke(() => _notifications.Show(title, body));
            }, _downloads, contactMap);
            if (_integrationIp is not null)
            {
                var ip = IPAddress.Parse(_integrationIp);
                await ConnectAsync("wifi", ip.ToString(), async () => await WifiBoard.ConnectAsync(ip, diagnostic: message => _connectionDiagnostics.Enqueue(message)));
            }
            else if (_integrationTest)
            {
                var synthetic = _profiles.List().FirstOrDefault(p => p.Kind == "wifi" && p.Address == "127.0.0.1") ?? _profiles.Add("wifi", "127.0.0.1", "Synthetic test radio");
                var board = new SyntheticBoard(_testMessage, _expectedRecords is null ? null : () => _startupReady); _boards.Add(synthetic.Id, board); _connectedProfiles.Add(synthetic.Id, synthetic); _server.AddBoard(synthetic.Id, board);
            }
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _profile);
            await _web.EnsureCoreWebView2Async(environment);
            if (_candidate) await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.__MCC_NATIVE_CANDIDATE=true;");
            else await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.__MCC_NATIVE_TEMPORARY=true;");
            if (_updater is not null) await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.__MCC_NATIVE_UPDATE=true;window.__MCC_NATIVE_VERSION=" + JsonSerializer.Serialize(_updater.CurrentVersion) + ";");
            if (_integrationTest && _integrationIp is null && _seedHistory)
            {
                string key = "rcc6-history-" + string.Concat(Enumerable.Repeat("07", 32));
                string history = JsonSerializer.Serialize(new[] { new { id = "staged-history-test", key = "ch:0", text = "synthetic staged history", timestamp = 1, direction = "in", status = "received" } });
                await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("if(window.top===window)localStorage.setItem(" + JsonSerializer.Serialize(key) + "," + JsonSerializer.Serialize(history) + ");");
            }
            _web.CoreWebView2.NavigationStarting += (_, e) => {
                if (!e.Uri.StartsWith(_server.Origin + "/", StringComparison.Ordinal)) e.Cancel = true;
            };
            await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("""
                if (window.top === window) {
                  let next=0;const pending=new Map();
                  window.chrome.webview.addEventListener('message',e=>{const d=e.data;if(d?.type==='result'&&pending.has(d.id)){pending.get(d.id)(d.value);pending.delete(d.id)}if(d?.type==='scan-progress')document.getElementById('native-scan-status').textContent=d.waiting?'Waiting for replies…':`Scanning ${d.attempted} / ${d.total}`});
                  const call=(method,...args)=>new Promise(resolve=>{const id=++next;pending.set(id,resolve);window.chrome.webview.postMessage({id,method,args})});
                  window.pywebview = {api: {
                    board_list: (...a)=>call('board_list',...a),
                    board_connect_wifi: (...a)=>call('board_connect_wifi',...a), board_connect_ble: (...a)=>call('board_connect_ble',...a), board_scan_ble: (...a)=>call('board_scan_ble',...a),
                    board_connect_serial: (...a)=>call('board_connect_serial',...a),
                    open_firmware: (...a)=>call('open_firmware',...a),
                    open_hflink: (...a)=>call('open_hflink',...a),
                    toggle_hflink_split: ()=>call('toggle_hflink_split'),
                    undock_hflink: ()=>call('undock_hflink'),
                    open_hflink_inbox: ()=>call('open_hflink_inbox'),
                    default_network: (...a)=>call('default_network',...a), wifi_scan: (...a)=>call('wifi_scan',...a),
                    board_rename: (...a)=>call('board_rename',...a), board_disconnect: (...a)=>call('board_disconnect',...a), board_forget: (...a)=>call('board_forget',...a),
                    choose_offline_map: (...a)=>call('choose_offline_map',...a), save_terrain_plan: (...a)=>call('save_terrain_plan',...a), open_terrain_plan: (...a)=>call('open_terrain_plan',...a),
                    ports: (...a)=>call('ports',...a), gps_read: (...a)=>call('gps_read',...a),
                    export_full_backup: (...a)=>call('export_full_backup',...a), prepare_full_restore: (...a)=>call('prepare_full_restore',...a),
                    commit_full_restore: (...a)=>call('commit_full_restore',...a), cancel_full_restore: (...a)=>call('cancel_full_restore',...a),
                    open_radio_backup: (...a)=>call('open_radio_backup',...a), save_radio_recovery: (...a)=>call('save_radio_recovery',...a), save_pc_recovery: (...a)=>call('save_pc_recovery',...a),
                    minimize: (...a)=>call('minimize',...a), toggle_fullscreen: (...a)=>call('toggle_fullscreen',...a), exit_app: (...a)=>call('close',...a)
                  }};
                  if(window.__MCC_NATIVE_UPDATE){window.pywebview.api.check_app_update=(...a)=>call('check_app_update',...a);window.pywebview.api.install_app_update=(...a)=>call('install_app_update',...a)}
                  if(window.__MCC_NATIVE_CANDIDATE)window.pywebview.api.restore_local_credentials=(...a)=>call('restore_local_credentials',...a);
                  window.addEventListener('DOMContentLoaded',()=>{
                    const wifi=document.getElementById('wifi'),ble=document.getElementById('ble'),row=document.getElementById('wifi-mode').parentElement;
                    const saved=document.createElement('div');saved.innerHTML='<label>Saved Wi-Fi boards<select id="native-saved-wifi"><option value="">Choose a saved board</option></select></label><div class="row"><button type="button" id="native-connect-saved-wifi">Connect</button><button type="button" id="native-forget-wifi">Remove saved board</button></div>';wifi.prepend(saved);
                    async function refreshSaved(){const result=await window.pywebview.api.board_list(),select=document.getElementById('native-saved-wifi');select.replaceChildren(new Option('Choose a saved board',''));for(const board of result.boards||[])if(board.kind==='wifi'){const option=new Option(`${board.name} — ${board.address}`,board.id);option.dataset.address=board.address;select.add(option)}}
                    document.getElementById('add').addEventListener('click',refreshSaved);
                    document.getElementById('native-saved-wifi').onchange=e=>{document.getElementById('wifi-address').value=e.target.selectedOptions[0]?.dataset.address||''};
                    document.getElementById('native-connect-saved-wifi').onclick=()=>{const select=document.getElementById('native-saved-wifi'),option=select.selectedOptions[0];if(!select.value||!option?.dataset.address){document.getElementById('status').textContent='Choose a saved Wi-Fi board first.';return}document.getElementById('wifi-address').value=option.dataset.address;document.getElementById('wifi-connect').click()};
                    document.getElementById('native-forget-wifi').onclick=async()=>{const select=document.getElementById('native-saved-wifi'),id=select.value;if(!id){document.getElementById('status').textContent='Choose a saved Wi-Fi board first.';return}const label=select.selectedOptions[0]?.textContent||'this board';if(!confirm(`Remove ${label} from saved boards on this PC? This does not reset the radio.`))return;if(select.value!==id){document.getElementById('status').textContent='Board selection changed; nothing was removed.';return}const result=await window.pywebview.api.board_forget(id);if(result.error){document.getElementById('status').textContent=result.error;return}await refreshSaved();document.getElementById('wifi-address').value='';document.getElementById('status').textContent='Saved board removed.'};
                    const flash=document.createElement('button');flash.type='button';flash.textContent='Flash firmware';document.getElementById('add').after(flash);
                    flash.onclick=async()=>{const result=await window.pywebview.api.open_firmware();if(result.error)alert(result.error)};
                    const hf=document.createElement('button');hf.id='open-hflink';hf.type='button';hf.textContent='HFLink';flash.after(hf);
                    hf.onclick=async()=>{const result=await window.pywebview.api.open_hflink();if(result.error)alert(result.error)};
                    const split=document.createElement('button');split.id='split-hflink';split.type='button';split.textContent='Split view';
                    split.title='Show MeshCore and HFLink side by side';split.setAttribute('aria-pressed','false');hf.after(split);
                    split.onclick=async()=>{const result=await window.pywebview.api.toggle_hflink_split();if(result.error)alert(result.error)};
                    const hfActions=document.createElement('div');hfActions.id='hflink-actions';hfActions.popover='auto';
                    const undock=document.createElement('button');undock.id='undock-hflink';undock.type='button';undock.textContent='Undock HFLink';undock.autofocus=true;
                    hfActions.append(undock);document.body.append(hfActions);
                    hf.title='Right-click to undock HFLink';
                    hf.addEventListener('contextmenu',event=>{
                      event.preventDefault();
                      const bounds=hf.getBoundingClientRect();
                      hfActions.showPopover();
                      hfActions.style.left=Math.max(0,Math.min(bounds.left,innerWidth-hfActions.offsetWidth))+'px';
                      hfActions.style.top=bounds.bottom+'px';
                      undock.focus();
                    });
                    undock.onclick=async()=>{hfActions.hidePopover();hf.focus();const result=await window.pywebview.api.undock_hflink();if(result.error)alert(result.error)};
                    const unread=document.createElement('button');unread.id='hflink-unread';unread.type='button';unread.hidden=true;split.after(unread);
                    const unreadStatus=document.createElement('span');unreadStatus.className='toolbar-announcement';unreadStatus.setAttribute('role','status');unread.after(unreadStatus);
                    window.chrome.webview.addEventListener('message',e=>{
                      const d=e.data;
                      if(d?.type==='hflink-split'){split.setAttribute('aria-pressed',String(d.active));return}
                      if(d?.type!=='hflink-unread')return;
                      unread.hidden=d.count===0;
                      const text=d.count===0?'':d.count===1?`New message in HFLink · From ${d.from}`:`${d.count} new messages in HFLink · From ${d.from}`;
                      if(unread.textContent!==text){unread.textContent=text;unreadStatus.textContent=text}
                    });
                    unread.onclick=async()=>{const result=await window.pywebview.api.open_hflink_inbox();if(result.error)alert(result.error)};
                    const settingsButton=document.createElement('button');
                    settingsButton.id='native-app-settings';settingsButton.type='button';settingsButton.textContent='Settings';
                    document.getElementById('disconnect').after(settingsButton);
                    const appSettings=document.createElement('dialog');
                    appSettings.setAttribute('aria-labelledby','native-app-settings-title');
                    appSettings.innerHTML='<h2 id="native-app-settings-title">MeshCore Command Settings</h2><p>Back up this PC’s settings, saved boards, messages, Secure Coms, maps, HFLink and Mercury in an encrypted file.</p><label>Backup password<input id="native-backup-password" type="password" autocomplete="off" minlength="12" placeholder="At least 12 characters"></label><div class="row"><button type="button" id="native-backup-export">Export full backup</button><button type="button" id="native-backup-import">Restore backup</button><button type="button" id="native-backup-close">Close</button></div><p id="native-backup-status" role="status"></p>';
                    document.body.append(appSettings);
                    const password=document.getElementById('native-backup-password'),backupStatus=document.getElementById('native-backup-status');
                    const exportBackup=document.getElementById('native-backup-export'),importBackup=document.getElementById('native-backup-import'),closeSettings=document.getElementById('native-backup-close');
                    const backupButtons=[exportBackup,importBackup,closeSettings];
                    const snapshot=()=>Object.fromEntries(Object.entries(localStorage));
                    function checked(result){if(result.error)throw Error(result.error);return result}
                    async function runBackup(operation){
                        if(password.value.length<12){backupStatus.textContent='Enter a backup password of at least 12 characters.';password.focus();return}
                        backupButtons.forEach(button=>button.disabled=true);
                        try{await operation(password.value)}
                        catch(error){backupStatus.textContent=error.message||'Backup operation could not finish.'}
                        finally{password.value='';backupButtons.forEach(button=>button.disabled=false)}
                    }
                    settingsButton.onclick=()=>{backupStatus.textContent='';appSettings.showModal()};
                    closeSettings.onclick=()=>appSettings.close();
                    appSettings.addEventListener('close',()=>{password.value=''});
                    appSettings.addEventListener('cancel',event=>{if(closeSettings.disabled)event.preventDefault()});
                    exportBackup.onclick=()=>runBackup(async(pass)=>{
                        backupStatus.textContent='Preparing encrypted backup…';
                        const result=checked(await window.pywebview.api.export_full_backup(snapshot(),pass,null));
                        backupStatus.textContent=result.cancelled?'Export cancelled.':'Full app backup saved.';
                    });
                    importBackup.onclick=()=>runBackup(async(pass)=>{
                        backupStatus.textContent='Checking the backup and saving encrypted recovery…';
                        const api=window.pywebview.api,result=checked(await api.prepare_full_restore(snapshot(),pass,true));
                        if(result.cancelled){backupStatus.textContent='Restore cancelled.';return}
                        if(result.legacy_secure)throw Error('To restore an older Secure Coms backup, use the Encrypted backup section in the radio’s Settings page.');
                        if(!confirm('Restore this backup on this PC? Matching app data will be replaced. An encrypted recovery backup of your current data was saved.')){
                            await api.cancel_full_restore();backupStatus.textContent='Restore cancelled.';return;
                        }
                        const previous=[];
                        try{
                            for(const [key,value] of Object.entries(result.storage)){
                                previous.push([key,localStorage.getItem(key)]);
                                localStorage.setItem(key,value);
                            }
                            checked(await api.commit_full_restore(true));
                        }catch(error){
                            let rollbackFailed=false;
                            for(const [key,value] of previous.reverse())try{if(value===null)localStorage.removeItem(key);else localStorage.setItem(key,value)}catch{rollbackFailed=true}
                            await api.cancel_full_restore();
                            throw Error(error.message+(rollbackFailed?' Some settings could not be rolled back.':'')+' Recovery backup: '+result.recovery);
                        }
                        alert('App backup restored. Recovery backup saved to:\n'+result.recovery);
                        location.reload();
                    });
                    const scan=document.createElement('details');scan.innerHTML='<summary>Find a radio on Wi-Fi</summary><label>Subnet<input id="native-subnet" placeholder="192.168.1.0/24"></label><button type="button" id="native-wifi-scan">Scan network</button><span id="native-scan-status" role="status"></span><label>Discovered radios<select id="native-scan-results"><option value="">Scan for a radio</option></select></label>';wifi.append(scan);
                    scan.addEventListener('toggle',async()=>{if(scan.open&&!document.getElementById('native-subnet').value){const info=await window.pywebview.api.default_network();document.getElementById('native-subnet').value=info.network||''}});
                    document.getElementById('native-scan-results').onchange=e=>{if(e.target.value)document.getElementById('wifi-address').value=e.target.value};
                    document.getElementById('native-wifi-scan').onclick=async()=>{const button=document.getElementById('native-wifi-scan');button.disabled=true;try{const result=await window.pywebview.api.wifi_scan(document.getElementById('native-subnet').value),select=document.getElementById('native-scan-results');select.replaceChildren(new Option(result.error||`${result.devices.length} radios found`,''));for(const item of result.devices||[])select.add(new Option(item.ip,item.ip));document.getElementById('native-scan-status').textContent=result.error||'Scan complete.'}finally{button.disabled=false}};
                    const mode=document.createElement('button');mode.type='button';mode.textContent='USB';row.append(mode);
                    const panel=document.createElement('div');panel.hidden=true;panel.innerHTML='<label>USB serial port<select id="native-usb-port"></select></label><button type="button" id="native-usb-refresh">Refresh ports</button> <button type="button" id="native-usb-connect">Connect USB board</button>';
                    ble.after(panel);
                    document.getElementById('wifi-mode').addEventListener('click',()=>panel.hidden=true);
                    document.getElementById('ble-mode').addEventListener('click',()=>panel.hidden=true);
                    async function refreshPorts(){const items=await window.pywebview.api.ports(),select=document.getElementById('native-usb-port');select.replaceChildren(new Option(items.length?'Choose a port':'No serial ports found',''));for(const item of items)select.add(new Option(item.name,item.port))}
                    mode.onclick=async()=>{wifi.hidden=true;ble.hidden=true;panel.hidden=false;await refreshPorts()};
                    document.getElementById('native-usb-refresh').onclick=refreshPorts;
                    document.getElementById('native-usb-connect').onclick=async()=>{const button=document.getElementById('native-usb-connect');button.disabled=true;try{const result=await window.pywebview.api.board_connect_serial(document.getElementById('native-usb-port').value);if(result.error){document.getElementById('status').textContent=result.error;return}document.getElementById('connect').close();window.dispatchEvent(new Event('pywebviewready'))}finally{button.disabled=false}};
                    window.dispatchEvent(new Event('pywebviewready'));
                  });
                }
                """);
            _web.CoreWebView2.WebMessageReceived += async (_, e) => {
                if (e.Source != _server.Origin + "/") return;
                await HandleRequestAsync(e.WebMessageAsJson);
            };
            _web.CoreWebView2.NavigationCompleted += async (_, e) => {
                if (!e.IsSuccess) return;
                UpdateHfUnread(_hfUnread);
                PublishHfLinkSplit();
                if (_startupReady) return;
                try
                {
                    for (int attempt = 0; attempt < 100 && !_closing && !IsDisposed; attempt++)
                    {
                        string ready = await _web.CoreWebView2.ExecuteScriptAsync("document.getElementById('add') !== null && !!window.pywebview?.api?.board_list");
                        if (ready == "true")
                        {
                            if (_expectedRecords is not null)
                            {
                                byte[] actual = CandidateProfileAudit.Hash(await _web.CoreWebView2.ExecuteScriptAsync(CandidateProfileAudit.CaptureScript));
                                if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(_expectedRecords, actual))
                                    throw new IOException("Copied profile records changed while starting the candidate.");
                            }
                            _startupReady = true;
                            if (_candidate && _testReceipt is not null) await StartupHealthGate.WriteAsync(_testReceipt, _testNonce!);
                            break;
                        }
                        await Task.Delay(100);
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
                {
                    System.Diagnostics.Debug.WriteLine("Startup readiness check failed: " + error.GetType().Name);
                    if (_expectedRecords is not null)
                    {
                        _startupFailed = true; Environment.ExitCode = 1;
                        if (!IsDisposed && !_closing) BeginInvoke(Close);
                    }
                }
            };
            if (_smokeTest)
                _web.CoreWebView2.NavigationCompleted += async (_, e) => {
                    if (!e.IsSuccess) Environment.ExitCode = 1;
                    else
                    {
                        if (_integrationTest)
                        {
                            Environment.ExitCode = 1;
                            for (int i = 0; i < (_integrationIp is null ? 50 : 150); i++)
                            {
                                await Task.Delay(200);
                                string expression = "!!document.getElementById('native-usb-connect') && !!document.querySelector('iframe')?.contentDocument?.getElementById('message-input') && !!document.querySelector('iframe')?.contentDocument?.getElementById('situation-map')";
                                if (_integrationIp is not null) expression += " && document.querySelector('iframe')?.contentDocument?.getElementById('link-label')?.textContent === 'Connected' && document.querySelector('iframe')?.contentDocument?.getElementById('node-id')?.textContent?.startsWith('ID ')";
                                else expression += " && document.querySelector('iframe')?.contentDocument?.getElementById('node-id')?.textContent?.startsWith('ID ') && !document.querySelector('iframe')?.contentDocument?.getElementById('nav-unread')?.hidden";
                                string state = await _web.CoreWebView2.ExecuteScriptAsync(expression);
                                if (state == "true") { Environment.ExitCode = 0; break; }
                            }
                            if (Environment.ExitCode == 0)
                            {
                                string version = JsonSerializer.Serialize(typeof(PreviewWindow).Assembly.GetName().Version?.ToString(3));
                                string branding = await _web.CoreWebView2.ExecuteScriptAsync("(()=>{const d=document.querySelector('iframe')?.contentDocument;return !!d?.querySelector('.brand')?.textContent.includes('MeshCore Command') && !!d?.getElementById('desktop-build')?.textContent.includes(" + version + ")})()");
                                if (branding != "true") Environment.ExitCode = 1;
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                string settingsReady = await _web.CoreWebView2.ExecuteScriptAsync("""
                                    (()=>{const b=document.getElementById('native-app-settings');if(b?.previousElementSibling?.id!=='disconnect')return false;
                                    b.click();const opened=document.getElementById('native-backup-export')?.closest('dialog')?.open;
                                    document.getElementById('native-backup-close')?.click();return opened===true;})()
                                    """);
                                if (settingsReady != "true") Environment.ExitCode = 1;
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                const string openHfLink = "document.getElementById('open-hflink').click()";
                                await _web.CoreWebView2.ExecuteScriptAsync("window.hfLinkRadioFrame = document.querySelector('iframe'); " + openHfLink);
                                for (int attempt = 0; attempt < 50 && _hfLinkView?.Visible != true; attempt++) await Task.Delay(100);
                                var view = _hfLinkView;
                                if (view is null || !view.Visible || view.FindForm() != this || _web.Visible ||
                                    view.Controls.Find("hfLinkBack", true).SingleOrDefault() is not Button back)
                                    Environment.ExitCode = 1;
                                else
                                {
                                    back.PerformClick();
                                    if (!_web.Visible || view.Visible || await _web.CoreWebView2.ExecuteScriptAsync(
                                        "window.hfLinkRadioFrame === document.querySelector('iframe')") != "true") Environment.ExitCode = 1;
                                    if (Environment.ExitCode == 0 && !await CheckHfLinkSplitAsync(view, back))
                                    {
                                        Console.Error.WriteLine("HFLink split workspace check failed.");
                                        Environment.ExitCode = 1;
                                    }
                                    if (Environment.ExitCode == 0)
                                    {
                                        string menuOpened = await _web.CoreWebView2.ExecuteScriptAsync("""
                                            (()=>{document.getElementById('open-hflink').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true}));
                                            const open=document.querySelector('#hflink-actions:popover-open')!==null;
                                            if(open)document.getElementById('undock-hflink').click();
                                            return open})()
                                            """);
                                        for (int attempt = 0; attempt < 50 && _hfLinkWindow?.Visible != true; attempt++) await Task.Delay(100);
                                        if (menuOpened != "true" || _hfLinkSplit || _hfLinkWindow is not { Visible: true } window || view.FindForm() != window ||
                                            !_web.Visible || back.Text != "Dock HFLink" || await _web.CoreWebView2.ExecuteScriptAsync(
                                                "window.hfLinkRadioFrame === document.querySelector('iframe')") != "true")
                                            Environment.ExitCode = 1;
                                        back.PerformClick();
                                        if (_hfLinkWindow is not null || _hfLinkView != view || view.FindForm() != this ||
                                            _web.Visible || !view.Visible || !await CheckJs8HfLinkAsync(view, _hfLinkTestDirectory!))
                                            Environment.ExitCode = 1;
                                        await ReturnToRadioAsync();
                                        if (Environment.ExitCode == 0 &&
                                            (!await CheckHfUnreadAlertsAsync(view) || !await CheckJs8DeliveryAsync(view)))
                                            Environment.ExitCode = 1;
                                    }
                                }
                            }
                            if (Environment.ExitCode != 0 && _integrationIp is not null)
                            {
                                string checks = await _web.CoreWebView2.ExecuteScriptAsync("(()=>{const f=document.querySelector('iframe'),d=f?.contentDocument;return JSON.stringify({usb:!!document.getElementById('native-usb-connect'),frame:!!d,message:!!d?.getElementById('message-input'),map:!!d?.getElementById('situation-map'),connected:d?.getElementById('link-label')?.textContent === 'Connected',identity:!!d?.getElementById('node-id')?.textContent?.startsWith('ID '),waiting:d?.getElementById('node-id')?.textContent?.startsWith('Waiting'),hidden:d?.hidden,active:f?.contentWindow?.__MCC_BOARD_ACTIVE,home:!!d?.querySelector('[data-view=home].active')})})()");
                                File.WriteAllText(Path.Combine(Path.GetTempPath(), "mcc-native-wifi-check.txt"), checks);
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('iframe').contentDocument.querySelector('button[data-view=messages]').click();document.querySelector('iframe').contentDocument.getElementById('messages-channels').click();");
                                string expected = JsonSerializer.Serialize(_testMessage);
                                Environment.ExitCode = 1;
                                for (int i = 0; i < 50; i++)
                                {
                                    string found = await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('iframe').contentDocument.getElementById('message-list').textContent.includes(" + expected + ") && document.querySelector('iframe').contentDocument.getElementById('message-list').textContent.includes('synthetic staged history')");
                                    if (found == "true") { Environment.ExitCode = 0; break; }
                                    await Task.Delay(200);
                                }
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                string editLayout = await _web.CoreWebView2.ExecuteScriptAsync("""
                                    (() => {
                                        const doc = document.querySelector('iframe').contentDocument;
                                        const header = doc.querySelector('.conversation-head');
                                        const editor = doc.getElementById('conversation-edit-form');
                                        const messages = doc.getElementById('message-list');
                                        const composer = doc.getElementById('composer');
                                        const bounds = element => {
                                            const { top, bottom, height } = element.getBoundingClientRect();
                                            return { top, bottom, height };
                                        };
                                        const before = bounds(messages);
                                        doc.getElementById('conversation-edit').click();
                                        const opened = !editor.hidden &&
                                            bounds(editor).top >= bounds(header).bottom - 1 &&
                                            bounds(editor).bottom <= bounds(messages).top + 1 &&
                                            bounds(messages).height > 0 &&
                                            bounds(messages).bottom <= bounds(composer).top + 1;
                                        const openBounds = [header, editor, messages, composer].map(bounds);
                                        const editorVisible = !editor.hidden;
                                        doc.getElementById('conversation-edit-cancel').click();
                                        const after = bounds(messages);
                                        return opened && editor.hidden &&
                                            Math.abs(after.top - before.top) <= 1 &&
                                            Math.abs(after.bottom - before.bottom) <= 1 ||
                                            { opened, editorVisible, hidden: editor.hidden, openBounds, before, after,
                                                disabled: doc.getElementById('conversation-edit').disabled };
                                    })()
                                    """);
                                if (editLayout != "true")
                                {
                                    Console.Error.WriteLine("Channel editor layout check failed: " + editLayout);
                                    Environment.ExitCode = 1;
                                }
                                for (int i = 0; i < 30; i++)
                                {
                                    string path = await _web.CoreWebView2.ExecuteScriptAsync("""
                                        (() => {
                                            const doc = document.querySelector('iframe').contentDocument;
                                            const row = [...doc.querySelectorAll('#message-list .message-table tbody tr')]
                                                .find(row => row.querySelector('.message-cell-from')?.textContent === 'Synthetic');
                                            const button = row?.querySelector('.message-view-path');
                                            const dialog = doc.getElementById('channel-path-dialog');
                                            if (!button || button.hidden) return false;
                                            button.click();
                                            const ids = [...doc.querySelectorAll('#channel-path-hops li')].map(item => item.textContent);
                                            dialog.close();
                                            return ids.join('/') === 'Unknown repeater · 1234/Unknown repeater · ABCD';
                                        })()
                                        """);
                                    if (path == "true") break;
                                    if (i == 29)
                                    {
                                        Console.Error.WriteLine("Channel message path dialog check failed.");
                                        Environment.ExitCode = 1;
                                    }
                                    await Task.Delay(100);
                                }
                                string share = await _web.CoreWebView2.ExecuteScriptAsync("""
                                    (() => {
                                        const doc = document.querySelector('iframe').contentDocument;
                                        const button = doc.getElementById('conversation-share-channel');
                                        const dialog = doc.getElementById('channel-share-dialog');
                                        const link = doc.getElementById('channel-share-link');
                                        if (!doc.getElementById('conversation-subtitle').textContent.startsWith('Public channel') ||
                                            button.disabled || button.hidden) return false;
                                        button.click();
                                        if (!dialog.open || !link.hidden || link.value) return false;
                                        doc.getElementById('channel-share-reveal').click();
                                        const invite = new URL(link.value);
                                        dialog.close();
                                        return invite.protocol === 'meshcore:' && invite.hostname === 'channel' &&
                                            invite.pathname === '/add' && invite.searchParams.get('name') === 'Public' &&
                                            invite.searchParams.get('secret') === '8b3387e9c5cdea6ac9e5edbaa115cd72';
                                    })()
                                    """);
                                if (share != "true")
                                {
                                    Console.Error.WriteLine("Channel share dialog check failed: " + share);
                                    Environment.ExitCode = 1;
                                }
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                string startedImport = await _web.CoreWebView2.ExecuteScriptAsync("""
                                    (() => {
                                        const frame = document.querySelector('iframe');
                                        const doc = frame.contentDocument;
                                        doc.querySelector('button[data-view=contacts]').click();
                                        doc.getElementById('contacts-add-link').click();
                                        const input = doc.getElementById('contact-link-input');
                                        input.value = 'meshcore://contact/add?name=Radio%20Link%20Test&public_key=' + '9c'.repeat(32) + '&type=1';
                                        input.dispatchEvent(new frame.contentWindow.Event('input'));
                                        const save = doc.getElementById('contact-link-save');
                                        if (save.disabled || !doc.getElementById('contact-link-name').textContent.includes('Radio Link Test'))
                                            return false;
                                        save.click();
                                        return true;
                                    })()
                                    """);
                                string imported = "false";
                                if (startedImport == "true")
                                {
                                    for (int i = 0; i < 50 && imported != "true"; i++)
                                    {
                                        imported = await _web.CoreWebView2.ExecuteScriptAsync("""
                                            (() => {
                                                const doc = document.querySelector('iframe').contentDocument;
                                                return !doc.getElementById('contact-link-dialog').open &&
                                                    doc.getElementById('contact-title').textContent === 'Radio Link Test' &&
                                                    doc.getElementById('contact-key').textContent === '9c'.repeat(32);
                                            })()
                                            """);
                                        if (imported != "true") await Task.Delay(100);
                                    }
                                }
                                if (imported != "true")
                                {
                                    Console.Error.WriteLine("Contact link import check failed.");
                                    Environment.ExitCode = 1;
                                }
                            }
                            if (_integrationIp is null && !_seedHistory && Environment.ExitCode == 0)
                            {
                                string preserved = await _web.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('mcc-profile-secure-test')==='synthetic-secret-reference' && localStorage.getItem('mcc-profile-map-test')==='synthetic-map'");
                                if (preserved != "true") Environment.ExitCode = 1;
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                for (int i = 0; i < 50 && Volatile.Read(ref _syntheticMessageNotification) == 0; i++)
                                    await Task.Delay(100);
                                if (Volatile.Read(ref _syntheticMessageNotification) == 0) Environment.ExitCode = 1;
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                WindowState = FormWindowState.Normal;
                                Rectangle originalBounds = Bounds;
                                FormBorderStyle originalBorder = FormBorderStyle;
                                await _web.CoreWebView2.ExecuteScriptAsync("window.pywebview.api.toggle_fullscreen();");
                                for (int i = 0; i < 50 && !_fullscreen; i++) await Task.Delay(100);
                                if (!_fullscreen || FormBorderStyle != FormBorderStyle.None || Bounds != Screen.FromControl(this).Bounds)
                                    Environment.ExitCode = 1;
                                await _web.CoreWebView2.ExecuteScriptAsync("window.pywebview.api.toggle_fullscreen();");
                                for (int i = 0; i < 50 && _fullscreen; i++) await Task.Delay(100);
                                if (_fullscreen || FormBorderStyle != originalBorder || WindowState != FormWindowState.Normal || Bounds != originalBounds)
                                    Environment.ExitCode = 1;
                            }
                            if (Environment.ExitCode == 0)
                            {
                                WindowState = FormWindowState.Minimized;
                                await Task.Delay(500);
                                WindowState = FormWindowState.Normal;
                                Environment.ExitCode = 1;
                                for (int i = 0; i < 50; i++)
                                {
                                    string connected = await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('iframe')?.contentDocument?.getElementById('link-label')?.textContent === 'Connected'");
                                    if (connected == "true") { Environment.ExitCode = 0; break; }
                                    await Task.Delay(100);
                                }
                            }
                            if (_integrationIp is null && Environment.ExitCode == 0)
                            {
                                await _web.CoreWebView2.ExecuteScriptAsync("window.__scanOrder=[];window.pywebview.api.wifi_scan('127.0.0.1/32').then(()=>window.__scanOrder.push('scan'));window.pywebview.api.board_list().then(()=>window.__scanOrder.push('list'));");
                                Environment.ExitCode = 1;
                                for (int i = 0; i < 70; i++)
                                {
                                    string order = await _web.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__scanOrder)");
                                    if (order.Contains("scan") && order.Contains("list"))
                                    { Environment.ExitCode = order.IndexOf("list", StringComparison.Ordinal) < order.IndexOf("scan", StringComparison.Ordinal) ? 0 : 1; break; }
                                    await Task.Delay(100);
                                }
                            }
                        }
                        else
                        {
                            string result = await _web.CoreWebView2.ExecuteScriptAsync("document.getElementById('add') !== null && !!window.pywebview?.api?.board_list");
                            Environment.ExitCode = result == "true" ? 0 : 1;
                        }
                    }
                    if (_startupFailed) Environment.ExitCode = 1;
                    if (Environment.ExitCode == 0 && _expectedRecords is not null && _testReceipt is null)
                    {
                        for (int attempt = 0; attempt < 100 && !_startupReady; attempt++) await Task.Delay(100);
                        if (!_startupReady) Environment.ExitCode = 1;
                    }
                    if (Environment.ExitCode == 0 && _testReceipt is not null && !_candidate)
                    {
                        try
                        {
                            for (int attempt = 0; attempt < 100 && !_startupReady; attempt++) await Task.Delay(100);
                            if (!_startupReady) throw new IOException("Native shell did not confirm readiness.");
                            await StartupHealthGate.WriteAsync(_testReceipt, _testNonce!);
                        }
                        catch { Environment.ExitCode = 1; }
                    }
                    if (Environment.ExitCode == 0 && _memorySeconds > 0)
                    {
                        var timer = System.Diagnostics.Stopwatch.StartNew(); int disconnectedSamples = 0; var interruptions = new List<object>();
                        while (timer.Elapsed < TimeSpan.FromSeconds(_memorySeconds))
                        {
                            await Task.Delay(TimeSpan.FromSeconds(2));
                            string connected = await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('iframe')?.contentDocument?.getElementById('link-label')?.textContent === 'Connected'");
                            if (connected != "true") {
                                disconnectedSamples++;
                                string label = await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('iframe')?.contentDocument?.getElementById('link-label')?.textContent");
                                string status = label is "\"Reconnecting\"" or "\"Offline\"" or "\"Another tab active\"" ? label.Trim('"') : "other";
                                interruptions.Add(new { seconds = (int)timer.Elapsed.TotalSeconds, status, transportConnected = _boards.Values.All(board => board.Connected) });
                            }
                        }
                        if (disconnectedSamples != 0) Environment.ExitCode = 1;
                        File.WriteAllText(Path.Combine(Path.GetTempPath(), "mcc-native-connection-observation.json"), JsonSerializer.Serialize(new { seconds = _memorySeconds, disconnectedSamples, interruptions, transportEvents = _connectionDiagnostics.ToArray() }));
                        Console.WriteLine($"Connection observation: {disconnectedSamples} disconnected samples over {_memorySeconds} seconds.");
                    }
                    Close();
                };
            else if (_updater is not null)
                _web.CoreWebView2.NavigationCompleted += async (_, e) => {
                    if (!e.IsSuccess || _updatePrompted) return;
                    _updatePrompted = true;
                    bool installing = false;
                    try
                    {
                        var available = await _updater.CheckAsync();
                        if (available is null || IsDisposed || _closing || _firmwareDialog?.IsBusy == true || _downloads?.Status.Status == "running") return;
                        if (MessageBox.Show(this, $"MeshCore Command {available.Version} is available. Download and install it now? The app will close and restart.",
                            "MeshCore Command update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        installing = true;
                        _web.Enabled = false; if (_firmwareDialog is not null) _firmwareDialog.Enabled = false;
                        try { await _updater.StartAsync(available.Version); BeginInvoke(Close); }
                        catch { _web.Enabled = true; if (_firmwareDialog is not null) _firmwareDialog.Enabled = true; throw; }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { if (!IsDisposed && !_closing) { if (installing) MessageBox.Show(this, "The update could not be started. " + error.Message, "MeshCore Command update", MessageBoxButtons.OK, MessageBoxIcon.Error); else System.Diagnostics.Debug.WriteLine("Update check: " + error.GetType().Name); } }
                };
            _web.Source = new Uri(_server.Origin + "/");
        }
        catch (Exception error) { if (_smokeTest) { Environment.ExitCode = 1; File.WriteAllText(Path.Combine(Path.GetTempPath(), "mcc-preview-test-error.txt"), error.ToString()); } else MessageBox.Show(this, error.Message, "MeshCore Command could not start", MessageBoxButtons.OK, MessageBoxIcon.Error); Close(); }
    }

    private async Task HandleRequestAsync(string message)
    {
        long id = 0;
        object result;
        bool locked = false;
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            id = root.GetProperty("id").GetInt64();
            string method = root.GetProperty("method").GetString() ?? "";
            var args = root.GetProperty("args");
            // Scans and GPS reads can take seconds; they do not mutate board sessions
            // and must not block window controls or incoming host requests.
            if (method is not ("gps_read" or "wifi_scan" or "board_scan_ble" or "check_app_update"))
            { await _requests.WaitAsync(); locked = true; }
            string Arg(int index) => args[index].GetString() ?? "";
            switch (method)
            {
                case "board_list":
                    result = new { boards = _profiles.List().Concat(_serialProfiles.List()).Where(p => !_connectedProfiles.ContainsKey(p.Id)).Concat(_connectedProfiles.Values).Select(p => new { id = p.Id, kind = p.Kind, address = p.Address, name = p.Name, open = _boards.ContainsKey(p.Id), connected = _boards.TryGetValue(p.Id, out var board) && board.Connected }).ToArray() }; break;
                case "board_connect_wifi":
                    EnsureExperimental();
                    if (!IPAddress.TryParse(Arg(0), out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) throw new ArgumentException("Enter a valid IPv4 address.");
                    result = await ConnectAsync("wifi", ip.ToString(), async () => await WifiBoard.ConnectAsync(ip)); break;
                case "check_app_update":
                    if (_updater is null) throw new InvalidOperationException("Native updates are available only in an installed candidate.");
                    var release = await _updater.CheckAsync();
                    result = new { current = _updater.CurrentVersion, available = release is not null, version = release?.Version, prerelease = release?.Prerelease ?? false }; break;
                case "install_app_update":
                    if (_updater is null) throw new InvalidOperationException("Native updates are available only in an installed candidate.");
                    if (_firmwareDialog?.IsBusy == true || _downloads?.Status.Status == "running") throw new InvalidOperationException("Wait for firmware flashing and map downloads to finish before updating.");
                    _web.Enabled = false;
                    if (_firmwareDialog is not null) _firmwareDialog.Enabled = false;
                    try { await _updater.StartAsync(Arg(0)); }
                    catch { _web.Enabled = true; if (_firmwareDialog is not null) _firmwareDialog.Enabled = true; throw; }
                    result = new { ok = true }; BeginInvoke(Close); break;
                case "default_network":
                    try
                    {
                        using var route = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                        route.Connect("1.1.1.1", 80);
                        IPAddress local = ((IPEndPoint)route.LocalEndPoint!).Address;
                        var networkAddress = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
                            .FirstOrDefault(item => item.Address.Equals(local));
                        result = new { network = WifiDiscovery.SuggestedSubnet(local, networkAddress?.PrefixLength ?? 24) };
                    }
                    catch (System.Net.Sockets.SocketException) { result = new { network = "" }; }
                    break;
                case "wifi_scan":
                    if (!_integrationTest || Arg(0) != "127.0.0.1/32") EnsureExperimental();
                    var progress = new Progress<DiscoveryProgress>(p => {
                        if (!IsDisposed && _web.CoreWebView2 is not null) _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "scan-progress", attempted = p.Attempted, total = p.Total, waiting = p.Waiting }));
                    });
                    var radios = await WifiDiscovery.ScanAsync(Arg(0), progress);
                    result = new { devices = radios.Select(ip => new { ip = ip.ToString() }).ToArray() }; break;
                case "board_scan_ble":
                    EnsureExperimental();
                    result = new { devices = (await WindowsBleTransport.ScanAsync(TimeSpan.FromSeconds(10))).Select(d => new { name = d.Name, address = d.Address }).ToArray() }; break;
                case "board_connect_ble":
                    EnsureExperimental();
                    string address = Arg(0).ToUpperInvariant();
                    await WindowsBleTransport.PairAsync(address, Arg(1));
                    result = await ConnectAsync("ble", address, async () => new BleCompanion(await WindowsBleTransport.ConnectAsync(address))); break;
                case "board_connect_serial":
                    EnsureExperimental();
                    string port = Arg(0).ToUpperInvariant();
                    if (!UsbGps.Ports().Contains(port, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Select an available COM port.");
                    result = await ConnectAsync("serial", port, () => Task.FromResult<ICompanionBoard>(SerialCompanion.Open(port))); break;
                case "open_firmware":
                    if (!_experimentalFlash) throw new InvalidOperationException("Firmware flashing is disabled until the native flasher has been qualified.");
                    if (_firmwareDialog is null || _firmwareDialog.IsDisposed)
                    {
                        _firmwareDialog = new FirmwareDialog(port => _serialProfiles.List().Any(p => p.Address.Equals(port, StringComparison.OrdinalIgnoreCase) && _boards.ContainsKey(p.Id)));
                        _firmwareDialog.Show(this);
                    }
                    else _firmwareDialog.Activate();
                    result = new { ok = true }; break;
                case "open_hflink":
                    ShowHfLink();
                    result = new { ok = true }; break;
                case "toggle_hflink_split":
                    if (_hfLinkSplit) await ReturnToRadioAsync();
                    else ShowHfLinkSplit();
                    result = new { ok = true }; break;
                case "undock_hflink":
                    UndockHfLink();
                    result = new { ok = true }; break;
                case "open_hflink_inbox":
                    ShowHfLink();
                    _hfLinkView!.OpenUnreadInbox();
                    result = new { ok = true }; break;
                case "board_rename":
                    var liveProfile = _connectedProfiles.GetValueOrDefault(Arg(0));
                    if (liveProfile is not null && !_profiles.List().Concat(_serialProfiles.List()).Any(p => p.Id == liveProfile.Id && p.Kind == liveProfile.Kind && p.Address == liveProfile.Address))
                        throw new InvalidOperationException("Disconnect this board before renaming; the restored saved connections differ from this session.");
                    if (_serialProfiles.List().Any(p => p.Id == Arg(0))) _serialProfiles.Rename(Arg(0), Arg(1)); else _profiles.Rename(Arg(0), Arg(1));
                    if (liveProfile is not null) _connectedProfiles[liveProfile.Id] = liveProfile with { Name = Arg(1).Trim() };
                    result = new { ok = true }; break;
                case "board_forget":
                    string forget = Arg(0);
                    if (_boards.ContainsKey(forget)) throw new InvalidOperationException("Disconnect the board before removing its saved connection.");
                    if (_serialProfiles.List().Any(p => p.Id == forget)) _serialProfiles.Remove(forget); else _profiles.Remove(forget);
                    result = new { ok = true }; break;
                case "board_disconnect":
                    string remove = Arg(0); _server!.RemoveBoard(remove); _boards.Remove(remove); _connectedProfiles.Remove(remove); await _sessions.RemoveAsync(remove); result = new { ok = true }; break;
                case "choose_offline_map":
                    using (var dialog = new OpenFileDialog { Filter = "Offline maps|*.mbtiles;*.pmtiles", CheckFileExists = true })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        _offlineMap.Select(dialog.FileName);
                        Directory.CreateDirectory(_dataDirectory);
                        await File.WriteAllTextAsync(Path.Combine(_dataDirectory, "offline-map.json"), JsonSerializer.Serialize(new { path = dialog.FileName }));
                        var info = _offlineMap.Info;
                        result = new { available = info.Available, name = info.Name, format = info.Format, maxZoom = info.MaxZoom };
                    }
                    break;
                case "save_terrain_plan":
                    string plan = Arg(0);
                    byte[] planBytes = System.Text.Encoding.UTF8.GetBytes(plan);
                    if (planBytes.Length > 1_000_000) throw new ArgumentException("Plan exceeds the 1 MB limit.");
                    using (var dialog = new SaveFileDialog { Filter = "MeshCore terrain plan|*.mccplan", FileName = "MeshCore-Terrain-Plan.mccplan" })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        string temporary = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try { await File.WriteAllBytesAsync(temporary, planBytes); File.Move(temporary, dialog.FileName, true); }
                        finally { if (File.Exists(temporary)) File.Delete(temporary); }
                        result = new { ok = true };
                    }
                    break;
                case "open_terrain_plan":
                    using (var dialog = new OpenFileDialog { Filter = "MeshCore terrain plan|*.mccplan", CheckFileExists = true })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        if (new FileInfo(dialog.FileName).Length > 1_000_000) throw new ArgumentException("Plan exceeds the 1 MB limit.");
                        result = new { contents = await File.ReadAllTextAsync(dialog.FileName) };
                    }
                    break;
                case "ports": result = await SerialPortDescriptions.ListAsync(); break;
                case "gps_read":
                    var fix = await UsbGps.ReadAsync(Arg(0), args[1].GetInt32(), TimeSpan.FromSeconds(8));
                    result = new { latitude = fix.Latitude, longitude = fix.Longitude }; break;
                case "export_full_backup":
                    using (var dialog = new SaveFileDialog { Filter = "MeshCore full backup|*.mccfull", FileName = "MeshCore-Command-Full-Backup.mccfull" })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        byte[] archive = BackupSnapshot.Create(_dataDirectory, Storage(args[0]), _credentials.ListSaved(), OptionalRadio(args, 2));
                        await WriteAtomicAsync(dialog.FileName, BackupEnvelope.Encrypt(archive, Arg(1)));
                        result = new { ok = true };
                    }
                    break;
                case "prepare_full_restore":
                    _pendingRestore = null;
                    EnsureBackupRestoreReady(args.GetArrayLength() > 2 && args[2].ValueKind == JsonValueKind.True);
                    using (var dialog = new OpenFileDialog { Filter = "MeshCore backups|*.mccfull;*.mccbackup", CheckFileExists = true })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        if (new FileInfo(dialog.FileName).Length > BackupEnvelope.MaximumArchiveBytes + 1024L) throw new InvalidDataException("Backup exceeds the size limit.");
                        byte[] contents = await File.ReadAllBytesAsync(dialog.FileName);
                        if (!contents.AsSpan().StartsWith("MCCFULL1"u8))
                        {
                            if (contents.Length > 8_000_000) throw new InvalidDataException("Invalid or unsupported backup.");
                            using var legacy = JsonDocument.Parse(contents);
                            if (!legacy.RootElement.TryGetProperty("format", out var format) || format.GetString() != "MeshCoreCommandSecureBackup" ||
                                !legacy.RootElement.TryGetProperty("ciphertext", out var ciphertext) || ciphertext.ValueKind != JsonValueKind.String)
                                throw new InvalidDataException("Invalid or unsupported backup.");
                            result = new { legacy_secure = System.Text.Encoding.UTF8.GetString(contents) }; break;
                        }
                        byte[] archive = BackupEnvelope.Decrypt(contents, Arg(1));
                        var decoded = BackupArchive.Validate(archive);
                        string recovery = await SaveRecoveryAsync(Storage(args[0]), Arg(1), null);
                        var storage = Storage(decoded.Manifest.GetProperty("storage"));
                        _pendingRestore = archive; result = new { storage, recovery };
                    }
                    break;
                case "commit_full_restore":
                    EnsureBackupRestoreReady(args.GetArrayLength() > 0 && args[0].ValueKind == JsonValueKind.True);
                    if (_pendingRestore is null) throw new InvalidOperationException("No restore is ready.");
                    byte[] pending = _pendingRestore; _pendingRestore = null;
                    if (_hfLinkView is not null) await _hfLinkView.StopAsync();
                    BackupRestore.Apply(pending, _dataDirectory, _credentials);
                    DockHfLinkWindow(showView: false);
                    ShowMeshWorkspace();
                    _hfLinkView?.Dispose();
                    _hfLinkView = null;
                    _profiles = new BoardProfiles(Path.Combine(_dataDirectory, "boards.json"));
                    _serialProfiles = new BoardProfiles(Path.Combine(_dataDirectory, "serial-boards.json"), allowSerial: true);
                    await LoadOfflineMapAsync();
            string hfDatabase = Path.Combine(_dataDirectory, "hflink-native.sqlite3");
            if (!_integrationTest && File.Exists(hfDatabase))
            {
                try { _hfUnread = new HfLink(hfDatabase).Js8Unread(); }
                catch (Microsoft.Data.Sqlite.SqliteException error) { System.Diagnostics.Debug.WriteLine(error.Message); }
            }
                    result = new { ok = true }; break;
                case "cancel_full_restore": _pendingRestore = null; result = new { ok = true }; break;
                case "save_pc_recovery": result = new { recovery = await SaveRecoveryAsync(Storage(args[0]), Arg(1), null) }; break;
                case "restore_local_credentials":
                    if (!_candidate) throw new InvalidOperationException("Local credential recovery is available only in the native candidate.");
                    if (_firmwareDialog?.IsBusy == true || _downloads?.Status.Status == "running") throw new InvalidOperationException("Wait for firmware flashing and map downloads to finish before restoring credentials.");
                    EnsureSingleBoard();
                    string registry = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeshCore Command Native Candidate Data");
                    using (var dialog = new OpenFileDialog { Filter = "Local credential recovery|*.mcccred", InitialDirectory = Path.Combine(registry, "recovery"), CheckFileExists = true })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        string recovery = await CredentialRecovery.CreateAsync(registry, _credentials);
                        try { CredentialRecovery.Restore(dialog.FileName, _credentials); }
                        catch (Exception error) { throw new IOException("Credential restore failed. A recovery copy was saved at " + recovery + ". " + error.Message, error); }
                        result = new { ok = true, recovery }; BeginInvoke(Close);
                    }
                    break;
                case "save_radio_recovery": result = new { recovery = await SaveRecoveryAsync(Storage(args[0]), Arg(1), OptionalRadio(args, 2) ?? throw new ArgumentException("Current radio backup is missing.")) }; break;
                case "open_radio_backup":
                    EnsureSingleBoard();
                    using (var dialog = new OpenFileDialog { Filter = "MeshCore full backup|*.mccfull", CheckFileExists = true })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) { result = new { cancelled = true }; break; }
                        if (new FileInfo(dialog.FileName).Length > BackupEnvelope.MaximumArchiveBytes + 1024L) throw new InvalidDataException("Backup exceeds the size limit.");
                        var decoded = BackupArchive.Validate(BackupEnvelope.Decrypt(await File.ReadAllBytesAsync(dialog.FileName), Arg(0)));
                        if (!decoded.Manifest.TryGetProperty("radio", out var radio) || radio.ValueKind != JsonValueKind.Object) throw new InvalidDataException("This backup has no radio configuration.");
                        result = new { radio };
                    }
                    break;
                case "minimize": WindowState = FormWindowState.Minimized; result = new { ok = true }; break;
                case "toggle_fullscreen": ToggleFullScreen(); result = new { ok = true }; break;
                case "close": result = new { ok = true }; BeginInvoke(Close); break;
                default: result = new { error = "This feature is unavailable in this version of MeshCore Command." }; break;
            }
        }
        catch (Exception error) { result = new { error = error.Message }; }
        finally { if (locked) _requests.Release(); }
        if (!IsDisposed && _web.CoreWebView2 is not null)
            _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "result", id, value = result }));
    }

    private HfJs8View GetHfLinkView()
    {
        if (_closing) throw new InvalidOperationException("MeshCore Command is closing.");
        if (_hidingHfLink) throw new InvalidOperationException("Wait for HFLink to finish closing its view.");
        if (_hfLinkView is null)
        {
            string directory = _dataDirectory;
            if (_integrationTest && _integrationIp is null)
            {
                _hfLinkTestDirectory = Directory.CreateTempSubdirectory("mcc-hflink-preview-").FullName;
                directory = _hfLinkTestDirectory;
                var fixture = new HfLink(Path.Combine(directory, "hflink-native.sqlite3"));
                fixture.SaveStation(new HfStation("M0ABC"));
                const string device = "{0.0.0.00000000}.{01234567-89AB-CDEF-0123-456789ABCDEF}";
                fixture.SaveJs8Settings(new(Station: new("M0ABC", "IO91", device, device, "VOX", "", .2m, 0, 1500, true,
                    AutoCommandSpeed: true, MultiDecode: true)));
                fixture.Queue("G1XYZ", "Example message from the local operator");
            }
            var map = _server is not null && _web.CoreWebView2 is { } core
                ? new HfContactsMap(new Uri(_server.HfContactsMapUrl), core.Environment) : null;
            _hfLinkView = new HfJs8View(directory, _experimentalRadio && !_smokeTest, ReturnToRadioAsync, NotifyHfLinkMessage, map, UpdateHfUnread,
                showLab: Environment.GetCommandLineArgs().Contains("--hf-lab"));
            _hfLinkView.Hide();
            _workspace.Panel2.Controls.Add(_hfLinkView);
        }
        return _hfLinkView;
    }

    private void ShowHfLink()
    {
        var view = GetHfLinkView();
        if (_hfLinkWindow is { } window)
        {
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
            return;
        }

        if (_hfLinkSplit)
        {
            view.Select();
            return;
        }
        _workspace.Panel2Collapsed = false;
        _workspace.Panel1Collapsed = true;
        _web.Hide();
        view.SetViewLayout("Back to radio", split: false);
        view.Show();
        view.BringToFront();
        view.Select();
        view.EnterView();
    }

    private void ShowHfLinkSplit()
    {
        var view = GetHfLinkView();
        if (_hfLinkSplit) return;
        bool wasShowing = view.Visible;
        DockHfLinkWindow(showView: false);
        _workspace.Panel1Collapsed = false;
        _workspace.Panel2Collapsed = false;
        int max = _workspace.ClientSize.Width - _workspace.SplitterWidth - _workspace.Panel2MinSize;
        if (max >= _workspace.Panel1MinSize)
        {
            int distance = _hfLinkSplitDistance ?? _workspace.Width * 55 / 100;
            _workspace.SplitterDistance = Math.Clamp(distance, _workspace.Panel1MinSize, max);
        }
        _hfLinkSplit = true;
        view.SetViewLayout("Close split view", split: true);
        _web.Show();
        view.Show();
        if (!wasShowing) view.EnterView();
        view.Select();
        PublishHfLinkSplit();
    }

    private void ShowMeshWorkspace()
    {
        bool wasSplit = _hfLinkSplit;
        _hfLinkSplit = false;
        _workspace.Panel1Collapsed = false;
        _workspace.Panel2Collapsed = true;
        _web.Show();
        if (wasSplit) PublishHfLinkSplit();
    }

    private void PublishHfLinkSplit()
    {
        if (_closing || IsDisposed || _web.CoreWebView2 is not { } web) return;
        web.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "hflink-split", active = _hfLinkSplit }));
    }

    private void UndockHfLink()
    {
        var view = GetHfLinkView();
        if (_hfLinkWindow is not null)
        {
            ShowHfLink();
            return;
        }

        var window = new Form
        {
            Text = "MeshCore Command — HFLink", ClientSize = new Size(1120, 740),
            MinimumSize = new Size(760, 480), StartPosition = FormStartPosition.WindowsDefaultLocation,
            BackColor = view.BackColor, ShowInTaskbar = !_smokeTest
        };
        if (_smokeTest) window.Opacity = 0;
        _hfLinkWindow = window;
        window.FormClosing += async (_, _) =>
        {
            if (!ReferenceEquals(_hfLinkWindow, window)) return;
            DockHfLinkWindow(showView: false, closeWindow: false);
            if (_closing) return;
            try { await view.LeaveViewAsync(); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine("Closing HFLink window: " + error.Message); }
        };
        window.Controls.Add(view);
        view.SetViewLayout("Dock HFLink", split: false);
        ShowMeshWorkspace();
        view.Show();
        window.Show();
        view.EnterView();
    }

    private void DockHfLinkWindow(bool showView, bool closeWindow = true)
    {
        if (_hfLinkWindow is not { } window || _hfLinkView is not { } view) return;
        _hfLinkWindow = null;
        view.Hide();
        _workspace.Panel2.Controls.Add(view);
        ShowMeshWorkspace();
        view.SetViewLayout("Back to radio", split: false);
        if (closeWindow) window.Close();
        if (showView && !_closing)
        {
            RestoreAndActivate();
            ShowHfLink();
        }
    }

    private void UpdateHfUnread(HfInboxUnread unread)
    {
        _hfUnread = unread;
        if (_closing || IsDisposed || _web.CoreWebView2 is not { } web) return;
        web.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "hflink-unread", count = unread.Count, from = unread.Latest?.From }));
    }

    private void NotifyHfLinkMessage(HfMessage message)
    {
        bool viewingHfLink = _hfLinkWindow is { } window
            ? window.ContainsFocus && window.WindowState != FormWindowState.Minimized
            : _hfLinkView?.Visible == true && WindowState != FormWindowState.Minimized &&
                (!_hfLinkSplit || _hfLinkView.ContainsFocus);
        if (_closing || viewingHfLink) return;
        string title = message.Simulated ? "HFLink · Simulation" :
            message.Format == HfMessageFormat.Js8Public ? "HFLink · JS8Call broadcast" : "HFLink · JS8Call Inbox message";
        _notifications.Show(title, $"From {message.From} · To {message.To}\n{message.Text}", () => OpenHfLinkMessage(message));
    }

    private void OpenHfLinkMessage(HfMessage message)
    {
        if (_closing) return;
        if (_hfLinkWindow is null) RestoreAndActivate();
        ShowHfLink();
        _hfLinkView!.SelectMessage(message, clearFilter: true);
    }

    private async Task<bool> CheckHfLinkSplitAsync(HfJs8View view, Button back)
    {
        async Task<bool> ToolbarStateAsync(bool expected)
        {
            string pressed = expected ? "true" : "false";
            for (int attempt = 0; attempt < 30; attempt++)
            {
                string state = await _web.CoreWebView2.ExecuteScriptAsync(
                    "window.hfLinkRadioFrame === document.querySelector('iframe') && " +
                    $"document.getElementById('split-hflink').getAttribute('aria-pressed') === '{pressed}'");
                if (state == "true") return true;
                await Task.Delay(100);
            }
            return false;
        }

        const string toggle = "document.getElementById('split-hflink').click()";
        await _web.CoreWebView2.ExecuteScriptAsync(toggle);
        if (!await ToolbarStateAsync(true) || !_hfLinkSplit || !_web.Visible || !view.Visible ||
            view.Parent != _workspace.Panel2 || view.FindForm() != this || back.Text != "Close split view" ||
            _workspace.Panel1.Right >= _workspace.Panel2.Left) return false;

        int meshWidth = _web.Width, hfWidth = view.Width;
        _workspace.SplitterDistance -= 25;
        if (_web.Width >= meshWidth || view.Width <= hfWidth) return false;
        back.PerformClick();
        if (!await ToolbarStateAsync(false) || _hfLinkSplit || !_web.Visible || view.Visible) return false;

        await _web.CoreWebView2.ExecuteScriptAsync(toggle);
        return await ToolbarStateAsync(true) && _hfLinkSplit && _web.Visible && view.Visible;
    }

    private static async Task<bool> CheckJs8HfLinkAsync(HfJs8View view, string dataDirectory)
    {
        string longMessage = string.Concat(Enumerable.Repeat("PART OF A LONG MESSAGE ", 20)) + "… FINAL FRAME";
        using (var reader = view.CreateMessageReader(longMessage, "Band activity"))
        {
            if (reader.Controls.Find("hfLinkMessageReaderBody", true).SingleOrDefault() is not TextBox
                { Multiline: true, ReadOnly: true, WordWrap: true, ScrollBars: ScrollBars.Vertical } readerBody ||
                readerBody.Text != longMessage || reader.CancelButton is null)
                return false;
        }
        if (!CheckLabPttLease() || !CheckIcomCiV() || !CheckHamlib() || !CheckReceiveChannels() || !CheckNativeTransmitAudio() || !HfJs8View.ValidNativeChecksum("HELLO 80 M TEST", "OU-") ||
            HfJs8View.ValidNativeChecksum("HELLO 80 M TES", "OU-")) return false;
        if (view.Controls.Find("hfLinkWaterfallPlot", true).SingleOrDefault()?.Parent is not TableLayoutPanel waterfallArea ||
            waterfallArea.GetColumnWidths() is not [int waterfallWidth, int detailsWidth] ||
            waterfallWidth <= 0 || Math.Abs(waterfallWidth - detailsWidth) > 1)
            return false;
        if (Js8PhyLab.Executable() is not null && Js8PhyLab.CleanExecutable() is not null)
        {
            using var labView = new HfJs8View(dataDirectory, false, () => Task.CompletedTask, _ => { }, showLab: true);
            if (labView.Controls.Find("hfLabEngine", true).SingleOrDefault() is not ComboBox engine ||
                engine.Items.Count != 2 || engine.Items[1] as string != "gfsk8-modem-clean" ||
                labView.Controls.Find("hfLabTransmit", true).SingleOrDefault() is not Button labTx) return false;
            engine.SelectedIndex = 1;
            if (labTx.Enabled) return false;
        }
        string[] expectedTabs = ["Chat", "Contacts", "Inbox", "Stats"];
        if (view.Controls.Find("hfLinkNativeReceiver", true).Length != 0 ||
            view.Controls.Find("hfLinkRepeatBroadcast", true).SingleOrDefault() is not Button repeatBroadcast ||
            repeatBroadcast.Enabled ||
            view.Controls.Find("hfLinkJs8Settings", true).SingleOrDefault() is not Button ||
            view.Controls.Find("hfLinkJs8Tabs", true).SingleOrDefault() is not TabControl tabs ||
            !tabs.TabPages.Cast<TabPage>().Select(tab => tab.Text).SequenceEqual(expectedTabs) ||
            view.Controls.Find("hfLinkOpenBroadcast", true).Length != 0 ||
            view.Controls.Find("hfLinkToolbarBand", true).SingleOrDefault() is not ComboBox toolbarBand ||
            toolbarBand.Items.Count != 11 || toolbarBand.SelectedItem is not HfJs8SettingsDialog.BandPreset { Hz: 14_078_000 } ||
            view.Controls.Find("hfLinkTuneAntenna", true).SingleOrDefault() is not Button { Visible: false, Enabled: false } tuneAntenna ||
            tuneAntenna.Parent != toolbarBand.Parent ||
            view.Controls.Find("hfLinkSendBroadcast", true).SingleOrDefault() is not Button sendBroadcast ||
            view.Controls.Find("hfLinkDirectDraft", true).SingleOrDefault() is not TextBox direct ||
            view.Controls.Find("hfLinkBroadcastDraft", true).SingleOrDefault() is not TextBox broadcast ||
            view.Controls.Find("hfLinkChat", true).SingleOrDefault() is not DataGridView band ||
            view.Controls.Find("hfLinkHeartbeat", true).SingleOrDefault() is not Button { Enabled: false } heartbeat ||
            view.Controls.Find("hfLinkHeartbeatNow", true).SingleOrDefault() is not Button { Enabled: false, Text: "HB Now" } heartbeatNow ||
            view.Controls.Find("hfLinkCq", true).SingleOrDefault() is not Button { Enabled: false, Text: "CQ…" } cq ||
            heartbeat.Parent != toolbarBand.Parent || heartbeatNow.Parent != toolbarBand.Parent || cq.Parent != toolbarBand.Parent ||
            view.Controls.Find("hfLinkHideHeartbeats", true).SingleOrDefault() is not CheckBox hideHeartbeats ||
            view.Controls.Find("hfLinkChatSearch", true).SingleOrDefault() is not Button search ||
            view.Controls.Find("hfLinkChatSearchText", true).SingleOrDefault() is not TextBox searchText)
            return false;

        var commitBandSelection = typeof(ComboBox).GetMethod("OnSelectionChangeCommitted",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var bandSettings = new HfLink(Path.Combine(dataDirectory, "hflink-native.sqlite3"));
        foreach (int hz in new[] { 7_078_000, 14_078_000 })
        {
            toolbarBand.SelectedItem = HfJs8SettingsDialog.BandPresets.Single(band => band.Hz == hz);
            direct.Text = $"Editing draft while selecting {hz}";
            if (toolbarBand.SelectedItem is not HfJs8SettingsDialog.BandPreset selected || selected.Hz != hz) return false;
            commitBandSelection.Invoke(toolbarBand, [EventArgs.Empty]);
            if (bandSettings.Js8Settings().Station?.DialHz != hz) return false;
        }

        tabs.SelectTab("hfLinkInboxTab");
        direct.Text = "DIRECT DRAFT";
        tabs.SelectedIndex = 0;
        bool separate = tabs.SelectedIndex == 0 && !direct.Visible && broadcast.Visible && sendBroadcast.Visible &&
            !sendBroadcast.Enabled && broadcast.Text.Length == 0;
        broadcast.Text = "PUBLIC DRAFT";
        var endpoint = "{0.0.0.00000000}.{01234567-89AB-CDEF-0123-456789ABCDEF}";
        var audioSettings = new Js8LinkSettings(Station: new("M0ABC", "IO91", endpoint, endpoint, "VOX", "", .2m, 0, 1500, false,
            TxAudioAttenuationDb: 24));
        string profile = Path.Combine(dataDirectory, "synthetic-js8.ini");
        using (var settingsDialog = new HfJs8SettingsDialog(audioSettings))
        {
            if (view.Controls.Find("hfLinkTxAudioLevel", true).SingleOrDefault() is not TrackBar ||
                view.Controls.Find("hfLinkApplyTxAudio", true).Length != 0 ||
                view.Controls.Find("hfLinkRxAudioLevel", true).SingleOrDefault() is not TrackBar { Enabled: false } ||
                view.Controls.Find("hfLinkAutoRxAudio", true).SingleOrDefault() is not Button { Enabled: false } ||
                settingsDialog.Controls.Find("hfLinkTxAudioLevel", true).Length != 0 ||
                settingsDialog.Controls.Find("hfLinkReplyToCq", true).SingleOrDefault() is not CheckBox { Checked: false } ||
                settingsDialog.Controls.Find("hfLinkStationInfo", true).SingleOrDefault() is not TextBox { MaxLength: Js8StationSettings.InfoLimit } ||
                settingsDialog.Controls.Find("hfLinkBandPreset", true).SingleOrDefault() is not ComboBox bands ||
                settingsDialog.Controls.Find("hfLinkSettingsDial", true).SingleOrDefault() is not NumericUpDown dial ||
                bands.Items.Count != 12 || bands.SelectedIndex != 6 ||
                settingsDialog.AcceptButton is not Control save || save.Parent?.Dock != DockStyle.Bottom) return false;
            decimal[] expectedFrequencies = [1.8435m, 3.578m, 5.363m, 7.078m, 10.130m, 14.078m,
                18.104m, 21.078m, 24.922m, 28.078m, 50.318m];
            for (int index = 0; index < expectedFrequencies.Length; index++)
            {
                bands.SelectedIndex = index + 1;
                if (dial.Value != expectedFrequencies[index]) return false;
            }
            dial.Value = 7.0795m;
            if (bands.SelectedIndex != 0 || dial.Value != 7.0795m) return false;
            dial.Value = 7.078m;
            if (bands.SelectedIndex != 4) return false;
        }
        var audioStore = new HfLink(Path.Combine(dataDirectory, "hflink-native.sqlite3"));
        var originalSettings = audioStore.Js8Settings();
        audioStore.SaveJs8Settings(audioSettings);
        try
        {
            using var audioView = new HfJs8View(dataDirectory, connectAllowed: false, () => Task.CompletedTask, _ => { });
            if (audioView.Controls.Find("hfLinkTxAudioLevel", true).SingleOrDefault() is not TrackBar { Value: 21 } output)
                return false;
            output.Value = 15;
            if (audioStore.Js8Settings().Station?.TxAudioAttenuationDb != 30) return false;
        }
        finally { audioStore.SaveJs8Settings(originalSettings); }
        Js8ManagedModem.WriteProfile(profile, audioSettings, 2442);
        var profileLines = File.ReadAllLines(profile);
        if (!profileLines.Contains("OutAttenuation=240") || !profileLines.Contains("HoldPTT=false")) return false;
        using var heard = JsonDocument.Parse("""{"OFFSET":1039,"DIAL":14078000,"SNR":-17,"UTC":1769740328005,"FROM":"M0ABC","TO":"G1XYZ","CMD":" MSG","TEXT":"G1XYZ MSG HEARD ON BAND ♢"}""");
        using var snapshot = JsonDocument.Parse("""{"499":{"OFFSET":499,"DIAL":14078000,"SNR":-16,"UTC":1769740328000,"TEXT":"G2XYZ: @HB HEARTBEAT IO91 ♢"}}""");
        view.HandleApiMessage(new("RX.BAND_ACTIVITY", "", snapshot.RootElement));
        view.HandleApiMessage(new("RX.BAND_ACTIVITY", "", snapshot.RootElement));
        view.HandleApiMessage(new("RX.DIRECTED", "G1XYZ MSG HEARD ON BAND ♢", heard.RootElement));
        using var burstStart = JsonDocument.Parse("""{"DIAL":14078000,"OFFSET":1700,"SNR":-15,"UTC":1769740330000,"SPEED":1,"BITS":1}""");
        using var burstEnd = JsonDocument.Parse("""{"DIAL":14078000,"OFFSET":1701,"SNR":-14,"UTC":1769740340000,"SPEED":1,"BITS":2}""");
        view.HandleApiMessage(new("RX.ACTIVITY", "G3XYZ: G1XYZ HEL", burstStart.RootElement));
        view.HandleApiMessage(new("RX.ACTIVITY", "LO WORLD", burstEnd.RootElement));
        var fixture = new HfLink(Path.Combine(dataDirectory, "hflink-native.sqlite3"));
        fixture.RecordJs8Received(new("G2XYZ", "@ALLCALL", "PUBLIC TEST", "", DateTimeOffset.UnixEpoch.AddSeconds(1769740341), null),
            HfMessageFormat.Js8Public);
        tabs.SelectedIndex = 1;
        tabs.SelectedIndex = 0;
        bool hearsBand = band.Rows.Count == 4 && (string?)band.Rows[0].Cells[5].Value == "G2XYZ: @ALLCALL PUBLIC TEST" &&
            (string?)band.Rows[1].Cells[5].Value == "G3XYZ: G1XYZ HELLO WORLD" &&
            (string?)band.Rows[2].Cells[5].Value == "M0ABC: G1XYZ MSG HEARD ON BAND ♢";
        hideHeartbeats.Checked = true;
        bool filtered = band.Rows.Count == 3;
        search.PerformClick();
        searchText.Text = "hello world";
        for (int attempt = 0; attempt < 30 && band.Rows.Count != 1; attempt++) await Task.Delay(50);
        bool findsText = searchText.Visible && band.Rows.Count == 1 && (string?)band.Rows[0].Cells[5].Value == "G3XYZ: G1XYZ HELLO WORLD";
        search.PerformClick();
        tabs.SelectedIndex = 1;
        using var stations = JsonDocument.Parse("""
            {"M0ABC":{"GRID":"IO91","SNR":-16},"G1XYZ":{"GRID":"IO86","SNR":-12},"VK2ABC":{"GRID":"QF46","SNR":-12},"G3XYZ":{"SNR":-18}}
            """);
        view.HandleApiMessage(new("RX.CALL_ACTIVITY", "", stations.RootElement));
        bool mapWorks = await CheckHfContactsMapAsync(view, dataDirectory);
        view.HandleApiMessage(new("STATION.CALLSIGN", "M0ABC", default));
        using var report = JsonDocument.Parse("""{"FROM":"G1XYZ","TO":"M0ABC","CMD":" HEARTBEAT SNR","TEXT":"M0ABC HEARTBEAT SNR -08 ♢","OFFSET":1200,"UTC":1769740350007}""");
        view.HandleApiMessage(new("RX.DIRECTED", "M0ABC HEARTBEAT SNR -08 ♢", report.RootElement));
        var earlier = DateTimeOffset.FromUnixTimeMilliseconds(1769740349509);
        fixture.RecordJs8Received(new("G1XYZ", "M0ABC", "-11", "HEARTBEAT SNR", earlier, null), HfMessageFormat.Js8Direct);
        fixture.SaveJs8BandDecode(new(earlier, 14078000, 1200, -13, "G1XYZ: M0ABC HEARTBEAT SNR -11 ♢", Directed: true));
        using var directMessage = JsonDocument.Parse("""{"FROM":"G1XYZ","TO":"M0ABC","CMD":" MSG","TEXT":"M0ABC MSG -08 ♢","OFFSET":1200,"UTC":1769740360000}""");
        view.HandleApiMessage(new("RX.DIRECTED", "M0ABC MSG -08 ♢", directMessage.RootElement));
        using var modemInbox = JsonDocument.Parse("""{"MESSAGES":[{"type":"UNREAD","params":{"FROM":"G2XYZ","TO":"M0ABC","CMD":" MSG ","TEXT":"MESSAGE SAVED BY JS8CALL","UTC":"2026-01-30 05:53:00"}}]}""");
        view.HandleApiMessage(new("INBOX.MESSAGES", "", modemInbox.RootElement));
        tabs.SelectTab("hfLinkInboxTab");
        bool readsInbox = false;
        if (view.Controls.Find("hfLinkInbox", true).SingleOrDefault() is DataGridView { RowCount: 2 } inbox &&
            view.Controls.Find("hfLinkInboxBody", true).SingleOrDefault() is TextBox { Multiline: true, ReadOnly: true } body)
        {
            inbox.CurrentCell = inbox.Rows[0].Cells[0];
            bool readsStored = body.Text == "MESSAGE SAVED BY JS8CALL";
            inbox.CurrentCell = inbox.Rows[1].Cells[0];
            readsInbox = readsStored && body.Text == "-08" &&
                fixture.LoadJs8BandActivity(-1).Any(row => row.Text == "G1XYZ: M0ABC HEARTBEAT SNR -08 ♢");
        }
        return separate && hearsBand && filtered && findsText && mapWorks && readsInbox && band.VirtualMode &&
            !broadcast.Visible && direct.Visible && direct.Text == "DIRECT DRAFT";
    }

    private static bool CheckNativeTransmitAudio()
    {
        using var wave = new NAudio.Wave.RawSourceWaveStream(
            new MemoryStream(BitConverter.GetBytes((short)12000)), new NAudio.Wave.WaveFormat(12000, 16, 1));
        byte[] sample = new byte[sizeof(short)];
        foreach (int attenuation in new[] { 0, 18, 45 })
        {
            wave.Position = 0;
            int expected = (int)(short.MaxValue * Math.Pow(10, -attenuation / 20d));
            if (Js8LabTransmitter.TransmitAudio(wave, attenuation).Read(sample, 0, sample.Length) != sample.Length ||
                Math.Abs(BitConverter.ToInt16(sample) - expected) > 1)
                return false;
        }
        return true;
    }

    private static bool CheckReceiveChannels()
    {
        var stereo = new NAudio.Wave.WaveFormat(48_000, 16, 2);
        byte[] frame = [0x00, 0x40, 0x00, 0xE0]; // Left +0.5, right -0.25
        if (HfWaterfallSpectrum.ReadMonoFrame(frame, stereo, HfReceiveChannel.Left) != 0.5f ||
            HfWaterfallSpectrum.ReadMonoFrame(frame, stereo, HfReceiveChannel.Right) != -0.25f ||
            HfWaterfallSpectrum.ReadMonoFrame(frame, stereo, HfReceiveChannel.Mix) != 0.125f) return false;
        var mono = new NAudio.Wave.WaveFormat(48_000, 16, 1);
        HfWaterfallSpectrum.CheckChannel(mono, HfReceiveChannel.Mix);
        HfWaterfallSpectrum.CheckChannel(mono, HfReceiveChannel.Left);
        try { HfWaterfallSpectrum.CheckChannel(mono, HfReceiveChannel.Right); }
        catch (InvalidOperationException) { return true; }
        return false;
    }

    private static bool CheckHamlib()
    {
        var catalog = HamlibRig.ParseModels([
            "     1  Hamlib                 Dummy                   20240709.0      Stable      RIG_MODEL_DUMMY",
            "  1027  Yaesu                  FT-450                  20241118.4      Stable      RIG_MODEL_FT450",
            "  3073  Icom                   IC-7300                 20250517.14     Stable      RIG_MODEL_IC7300"
        ]);
        if (!catalog.Select(model => model.Name).SequenceEqual(["Icom IC-7300", "Yaesu FT-450"])) return false;
        int starts = 0, aborts = 0, polls = 0;
        if (!HamlibRig.RunTunerCycle(() => starts++, () => polls++ == 0, () => aborts++, CancellationToken.None) ||
            starts != 1 || polls != 2 || aborts != 0) return false;
        using var stopTune = new CancellationTokenSource();
        try
        {
            HamlibRig.RunTunerCycle(() => { starts++; stopTune.Cancel(); }, () => true, () => aborts++, stopTune.Token);
            return false;
        }
        catch (OperationCanceledException) when (stopTune.IsCancellationRequested) { }
        if (starts != 2 || aborts != 1) return false;
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "hamlib", "rigctl.exe"))) return true;
        if (!HamlibRig.Models().Any(model => model.Name == "Icom IC-7300")) return false;

        var dummy = new Js8StationSettings("M0ABC", "IO91", "", "", "CAT", "", .2m, 0, 1500, false,
            CatBaud: 0, CatRadio: Js8CatRadio.Hamlib, HamlibModel: 1);
        using var rig = new HamlibRig(dummy, testDummy: true);
        rig.Tune(14_078_000);
        rig.CheckTransmitDial(14_078_000);
        rig.SetPtt(true);
        rig.SetPtt(false);
        return true;
    }

    private static bool CheckIcomCiV()
    {
        byte[] frequency = IcomIc7610.EncodeFrequency(14_078_000);
        if (!frequency.SequenceEqual(new byte[] { 0x00, 0x80, 0x07, 0x14, 0x00 })) return false;

        var incoming = new Queue<byte>([
            0xFE, 0xFE, 0x98, 0xE0, 0x03, 0xFD, // USB echo
            0xFE, 0xFE, 0xE0, 0x94, 0xFA, 0xFD, // Another radio's reply
            0xFE, 0xFE, 0x00, 0x98, 0x00, .. frequency, 0xFD, // Transceive broadcast
            0xFE, 0xFE, 0xE0, 0x98, 0x03, .. frequency, 0xFD,
            0xFE, 0xFE, 0xE0, 0x98, 0xFB, 0xFD,
            0xFE, 0xFE, 0xE0, 0x98, 0xFA, 0xFD
        ]);
        if (!IcomIc7610.ReadResponse(incoming.Dequeue, 0x98, [0x03], 5).SequenceEqual(frequency)) return false;
        if (IcomIc7610.ReadResponse(incoming.Dequeue, 0x98, [0xFB], 0).Length != 0) return false;
        try { IcomIc7610.ReadResponse(incoming.Dequeue, 0x98, [0xFB], 0); }
        catch (IOException) { return incoming.Count == 0; }
        return false;
    }

    private static bool CheckLabPttLease()
    {
        var transitions = new List<bool>();
        int portCloses = 0;
        var lease = new Js8PttLease(asserted =>
        {
            transitions.Add(asserted);
            if (!asserted) throw new IOException("Synthetic serial deassertion failure.");
        }, () => portCloses++);
        lease.Assert(CancellationToken.None);
        lease.Release();
        lease.Release();
        try { lease.Assert(CancellationToken.None); }
        catch (OperationCanceledException)
        {
            return transitions.SequenceEqual([true, false]) && portCloses == 1;
        }
        return false;
    }

    private async Task<bool> CheckJs8DeliveryAsync(HfJs8View view)
    {
        var fixture = new HfLink(Path.Combine(_hfLinkTestDirectory!, "hflink-native.sqlite3"));
        await fixture.SubmitJs8Async("M0ABC", "G1XYZ", "HELLO", HfMessageFormat.Js8Direct,
            () => Task.CompletedTask, dialHz: 14_078_000);
        ShowHfLink();
        view.OpenUnreadInbox();
        if (view.Controls.Find("hfLinkInbox", true).SingleOrDefault() is not DataGridView inbox ||
            inbox.Columns["hfLinkResend"] is not { } resend) return false;
        var message = fixture.Js8InboxMessages().First(row => !row.Incoming);
        try
        {
            await view.SubmitNativeMessageAsync("G1XYZ MSG HELLO", message.To, message.Text, message.Format, resend: message.Id);
            return false;
        }
        catch (InvalidOperationException error) when (error.Message == "The gfsk8 modem is busy or unavailable.")
        {
            if (fixture.Js8InboxMessages().Single(row => row.Id == message.Id) != message) return false;
        }
        var reply = JsonSerializer.SerializeToElement(new
        {
            FROM = "G1XYZ", TO = "M0ABC", CMD = " ACK", TEXT = "M0ABC ACK ♢",
            DIAL = 14_078_000, OFFSET = 1679, UTC = message.Updated.AddSeconds(1).ToUnixTimeMilliseconds()
        });
        // Refresh the open Inbox from a synthetic stored message before checking the pre-ACK state.
        var poll = JsonSerializer.SerializeToElement(new
        {
            MESSAGES = new[] { new { type = "READ", @params = new
                { FROM = "G2XYZ", TO = "M0ABC", CMD = " MSG ", TEXT = "INBOX REFRESH", UTC = "2026-01-30 05:55:00" } } }
        });
        view.HandleApiMessage(new("INBOX.MESSAGES", "", poll));
        DataGridViewRow? FindMessage() => inbox.Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(row => string.Equals(row.Cells[4].Value as string, "HELLO", StringComparison.Ordinal));
        for (int i = 0; i < 30 && FindMessage() is null; i++) await Task.Delay(50);
        var before = FindMessage();
        if (before?.Cells[3].Value as string != "Awaiting ACK" || before.Cells[resend.Index].Value as string != "Resend") return false;
        view.HandleApiMessage(new("RX.DIRECTED", "M0ABC ACK ♢", reply));
        for (int i = 0; i < 30 && FindMessage()?.Cells[3].Value as string != "Sent and Received"; i++) await Task.Delay(50);
        var after = FindMessage();
        bool delivered = after?.Cells[3].Value as string == "Sent and Received" &&
            after.Cells[resend.Index].Value as string == "" && fixture.Js8Unread().Count == 0;
        var incoming = inbox.Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(row => row.Cells[4].Value as string == "INBOX REFRESH");
        if (after is null || incoming is null ||
            view.Controls.Find("hfLinkReply", true).SingleOrDefault() is not Button replyButton ||
            view.Controls.Find("hfLinkDestination", true).SingleOrDefault() is not TextBox destination ||
            view.Controls.Find("hfLinkDirectDraft", true).SingleOrDefault() is not TextBox draft) return false;
        draft.Text = "REPLY DRAFT";
        inbox.CurrentCell = after.Cells[0];
        replyButton.PerformClick();
        if (destination.Text != "G1XYZ" || draft.Text != "REPLY DRAFT") return false;
        inbox.CurrentCell = incoming.Cells[0];
        replyButton.PerformClick();
        if (destination.Text != "G2XYZ" || draft.Text != "REPLY DRAFT") return false;
        var slot = DateTimeOffset.UtcNow;
        view.ReceiveNative(new(slot, [new("head", 1, 1500, -12, 0, "G4XYZ: M0ABC MSG ", "G4XYZ", "M0ABC")]), 0);
        view.ReceiveNative(new(slot.AddSeconds(15), [new("middle", 0, 1501, -12, 0, "HELLO 80 M TEST O")]), 0);
        bool partialDidNotAck = view.PendingNativeAcknowledgements == 0;
        view.ReceiveNative(new(slot.AddSeconds(30), [new("last", 2, 1500, -12, 0, "U-")]), 0);
        bool decodedNative = fixture.Js8InboxMessages().Any(row => row.Incoming && row.From == "G4XYZ" && row.Text == "HELLO 80 M TEST");
        bool acknowledgedWhileUnread = view.PendingNativeAcknowledgements == 1 &&
            fixture.Js8Unread().Latest is { From: "G4XYZ", Unread: true };
        view.ReceiveNative(new(slot.AddSeconds(45),
            [new("invalid", 3, 1500, -12, 0, "G4XYZ: M0ABC MSG HELLO 80 M TEST BAD", "G4XYZ", "M0ABC")]), 0);
        bool invalidDidNotAck = view.PendingNativeAcknowledgements == 1;
        view.ReceiveNative(new(slot.AddSeconds(60), [new("noise", 3, 999, -2, 0, LowConfidence: true)]), 0);
        string? RxStat(string name) => view.Controls.Find($"hfLinkRxStats{name}", true).SingleOrDefault()?.Text;
        bool statisticsMatch = RxStat("Slots") == "5" && RxStat("Frames") == "4" &&
            RxStat("LastDecode") == slot.AddSeconds(60).ToUniversalTime().ToString("HH:mm:ss") &&
            RxStat("Snr") == "-12 dB" && RxStat("Offset") == "1500 Hz";
        view.SaveCommandContact("G4XYZ", enabled: true);
        const string enhancedId = "11AA22BB3333";
        void CommandPacket(string text, DateTimeOffset time, int speed = 0) =>
            view.HandleCommandDelivery(new("G4XYZ", "M0ABC", text, "MSG", time, -12), 14_078_000, 1500, speed);
        string confirmed = $"HFLC1 MSG {enhancedId} CONFIRMED TEXT";
        CommandPacket(confirmed, slot.AddMinutes(2));
        bool requiresLinkCheck = fixture.Js8InboxMessages().All(row => row.Js8DeliveryId != enhancedId);
        view.FastCommandListening = true;
        CommandPacket("HFLC1 CHECK 66BB55CC4444", slot.AddMinutes(3), speed: 1);
        bool requiresNormalLinkFirst = view.PendingNativeAcknowledgements == 1;
        CommandPacket("HFLC1 CHECK 44BB55CC6666", slot.AddMinutes(3));
        CommandPacket("HFLC1 CHECK 77BB55CC4444", slot.AddMinutes(3), speed: 1);
        CommandPacket(confirmed, slot.AddMinutes(4), speed: 1);
        CommandPacket(confirmed, slot.AddMinutes(5));
        bool commandReceipt = requiresNormalLinkFirst && view.PendingNativeAcknowledgements == 5 &&
            fixture.Js8InboxMessages().SingleOrDefault(row => row.Js8DeliveryId == enhancedId) is
                { From: "G4XYZ", Text: "CONFIRMED TEXT", Unread: true };
        const string partsId = "F33A900156BC";
        const string partsBody = "PLEASE CHECK BOTH RADIOS AND CONFIRM RECEIPT.";
        var parts = HfCommandParts.Split(partsBody);
        string hash = HfCommandParts.Checksum(partsBody);
        void Part(int index)
        {
            string wire = HfCommandParts.Compose("M0ABC", new("PART", partsId, hash, parts.Length, index, parts[index]));
            CommandPacket(wire["M0ABC MSG ".Length..], slot.AddMinutes(5), speed: 1);
        }
        Part(0);
        bool partsTransferred = fixture.Js8InboxMessages().All(message => message.Js8DeliveryId != partsId);
        CommandPacket("HFLC1 CHECK F2C101ABC123", slot.AddMinutes(5), speed: 1);
        Part(2);
        Part(1);
        partsTransferred &= fixture.Js8InboxMessages().All(message => message.Js8DeliveryId != partsId);
        Part(0);
        Part(2);
        partsTransferred &= fixture.Js8InboxMessages().SingleOrDefault(message => message.Js8DeliveryId == partsId)?.Text == partsBody;
        bool cqReply = CheckCqReply();
        fixture.HearJs8Stations([new("G1XYZ", DateTimeOffset.UtcNow.AddMinutes(10), HfMessageFormat.Js8Direct, false, "IO75")]);
        if (view.Controls.Find("hfLinkJs8Tabs", true).SingleOrDefault() is not TabControl tabs) return false;
        view.ReceiveNative(new(slot.AddMinutes(6), [
            new("heartbeat", 3, 1450, -9, 0, "VK2ABC: M0ABC HEARTBEAT SNR -04 MSG ID 12", "VK2ABC", "M0ABC"),
            new("overheard", 3, 1610, -11, 0, "G7XYZ: G4XYZ HEARTBEAT SNR -07", "G7XYZ", "G4XYZ"),
            new("partial", 1, 1800, -8, 0, "G8XYZ: M0ABC HEARTBEAT SNR -04", "G8XYZ", "M0ABC")]), 0);
        tabs.SelectTab("hfLinkStatsTab");
        bool stats = tabs.SelectedTab?.Text == "Stats" &&
            view.Controls.Find("hfStatsCountryMap", true).SingleOrDefault() is HfWorkedCountryMap { Visible: true } &&
            view.Controls.Find("hfStatsCountryTotals", true).SingleOrDefault() is DataGridView { RowCount: 2 } countryTotals &&
            countryTotals.Rows[0].Cells[1].Value as string == "Australia" &&
            countryTotals.Rows[1].Cells[1].Value as string == "Scotland" &&
            view.Controls.Find("hfStatsTwoWay", true).SingleOrDefault()?.Text == "2" &&
            view.Controls.Find("hfStatsCountries", true).SingleOrDefault()?.Text == "2" &&
            view.Controls.Find("hfStatsConfirmed", true).SingleOrDefault()?.Text == "1" &&
            view.Controls.Find("hfStatsHeartbeatReplies", true).SingleOrDefault()?.Text == "2" &&
            view.Controls.Find("hfLinkStatsContacts", true).SingleOrDefault() is DataGridView { RowCount: 2 } contactStats &&
            contactStats.Rows[0].Cells[0].Value as string == "VK2ABC" &&
            contactStats.Rows[0].Cells[6].Value is 1 &&
            contactStats.Rows[1].Cells[0].Value as string == "G1XYZ" &&
            contactStats.Rows[1].Cells[1].Value as string == "Scotland" &&
            contactStats.Rows[1].Cells[6].Value is 1;
        if (stats)
        {
            var map = (HfWorkedCountryMap)view.Controls.Find("hfStatsCountryMap", true).Single();
            var grid = (DataGridView)view.Controls.Find("hfLinkStatsContacts", true).Single();
            var clear = (Button)view.Controls.Find("hfStatsClearCountry", true).Single();
            float scale = Math.Min((map.ClientSize.Width - 8) / 360f, (map.ClientSize.Height - 8) / 165f);
            var australia = Point.Round(new PointF(map.ClientSize.Width / 2f + 135f * scale,
                map.ClientSize.Height / 2f + (7.5f + 25f) * scale));
            map.SelectAt(australia);
            stats = grid.RowCount == 1 && grid.Rows[0].Cells[0].Value as string == "VK2ABC" && clear.Visible;
            clear.PerformClick();
            stats &= grid.RowCount == 2 && !clear.Visible;
        }
        view.ReceiveNative(new(slot.AddMinutes(12), [
            new("slow", 3, 1450, -13, 0, "G8XYZ: M0ABC MSG HELLO 80 M TEST OU-", "G8XYZ", "M0ABC")]), 4);
        bool savedDecodeSpeed = fixture.Js8InboxMessages().Any(message =>
            message.Incoming && message.From == "G8XYZ" && message.Js8DecodeSpeed == 4);
        await fixture.SubmitJs8Async("M0ABC", "G2XYZ", "CHECK AT RELAY", HfMessageFormat.Js8Relay, () => Task.CompletedTask);
        await fixture.SubmitJs8Async("M0ABC", "G2XYZ", "TU 4 CQ SNR -12 GRID IO91 FT-450 DIPOLE",
            HfMessageFormat.Js8CqReply, () => Task.CompletedTask, dialHz: 14_078_000);
        tabs.SelectedIndex = 0;
        if (view.Controls.Find("hfLinkChat", true).SingleOrDefault() is not DataGridView chat ||
            view.Controls.Find("hfLinkDeleteBroadcast", true).SingleOrDefault() is not Button deleteBroadcast) return false;
        var sentReply = chat.Rows.Cast<DataGridViewRow>().SingleOrDefault(row =>
            row.Cells[4].Value as string == "Direct TX · Sent and Received" && row.Cells[5].Value as string == "M0ABC: G1XYZ HELLO");
        bool relayInChat = chat.Rows.Cast<DataGridViewRow>().Any(row =>
            row.Cells[4].Value as string == "Relay TX · Submitted" && row.Cells[5].Value as string == "M0ABC: G2XYZ CHECK AT RELAY");
        bool replyInChat = sentReply is not null && sentReply.Cells[1].Value as string == "14.078000 MHz";
        if (sentReply is not null) chat.CurrentCell = sentReply.Cells[0];
        bool cqInChat = chat.Rows.Cast<DataGridViewRow>().Any(row => row.Cells[4].Value as string == "CQ reply TX · Sent" &&
            row.Cells[5].Value as string == "M0ABC: G2XYZ TU 4 CQ SNR -12 GRID IO91 FT-450 DIPOLE");
        bool outgoingHistory = replyInChat && relayInChat && cqInChat && !deleteBroadcast.Enabled;
        await ReturnToRadioAsync();
        return outgoingHistory && stats && cqReply && delivered && decodedNative && partialDidNotAck && acknowledgedWhileUnread && invalidDidNotAck &&
            requiresLinkCheck && commandReceipt && partsTransferred && statisticsMatch && savedDecodeSpeed;
    }

    private bool CheckCqReply()
    {
        // Isolated view uses the same frame assembly and reply queue without opening a radio.
        using var view = new HfJs8View(_hfLinkTestDirectory!, false, () => Task.CompletedTask, _ => { });
        var start = DateTimeOffset.UtcNow;
        void Decode(string from, string to, string text, bool lowConfidence = false)
        {
            view.ReceiveNative(new(start, [new("test", 3, 1500, -12, 0, $"{from}: {to} {text}", from, to,
                LowConfidence: lowConfidence)]), 0);
            start = start.AddSeconds(15);
        }

        Decode("G1XYZ", "@ALLCALL", "CQ CQ CQ IO91");
        if (view.PendingNativeAcknowledgements != 0) return false;
        view.ReplyToCq = true;
        Decode("M0ABC", "@ALLCALL", "CQ CQ CQ IO91");
        Decode("G1XYZ", "@HB", "HEARTBEAT IO91");
        Decode("G1XYZ", "@ALLCALL", "CQ CQ CQ IO91", lowConfidence: true);
        Decode("G1XYZ", "@ALLCALL", "CQ HEARD EARLIER");
        if (view.PendingNativeAcknowledgements != 0) return false;
        Decode("G1XYZ", "@ALLCALL", "CQ CQ CQ IO91");
        Decode("G1XYZ", "@ALLCALL", "CQCQCQ IO91");
        return view.PendingNativeAcknowledgements == 1;
    }

    private async Task<bool> CheckHfUnreadAlertsAsync(HfJs8View view)
    {
        if (await _web.CoreWebView2.ExecuteScriptAsync("""
            (()=>{const b=document.getElementById('hflink-unread');if(b?.hidden!==false||!b.textContent.includes('2 new messages in HFLink'))return false;b.click();return true})()
            """) != "true") return false;
        for (int i = 0; i < 30 && (!view.Visible || _hfUnread.Count != 1); i++) await Task.Delay(50);
        if (!view.Visible || _hfUnread.Count != 1 ||
            view.Controls.Find("hfLinkUnreadAlert", true).SingleOrDefault() is not Button { Visible: true } badge ||
            !badge.Text.Contains("From G1XYZ", StringComparison.Ordinal)) return false;
        badge.PerformClick();
        var reopened = new HfLink(Path.Combine(_hfLinkTestDirectory!, "hflink-native.sqlite3"));
        bool cleared = _hfUnread.Count == 0 && reopened.Js8Unread().Count == 0 && !badge.Visible;
        await ReturnToRadioAsync();
        return cleared && await _web.CoreWebView2.ExecuteScriptAsync("document.getElementById('hflink-unread').hidden") == "true";
    }

    private static async Task<bool> CheckHfContactsMapAsync(HfJs8View view, string dataDirectory)
    {
        if (view.Controls.Find("hfLinkContacts", true).SingleOrDefault() is not DataGridView list || !list.VirtualMode ||
            view.Controls.Find("hfLinkShowAllContacts", true).SingleOrDefault() is not Button showAll ||
            view.Controls.Find("hfLinkContactSearch", true).SingleOrDefault() is not TextBox contactSearch ||
            view.Controls.Find("hfLinkContactsMap", true).SingleOrDefault() is not WebView2 map)
            return false;

        async Task<bool> WaitForAsync(string expression)
        {
            for (int attempt = 0; attempt < 70; attempt++)
            {
                if (map.CoreWebView2 is { } core &&
                    await core.ExecuteScriptAsync(expression) == "true") return true;
                await Task.Delay(100);
            }
            return false;
        }

        const string all = "document.querySelectorAll('.hf-contact-marker').length===3 && document.getElementById('position')?.textContent.includes('1 without a locator')";
        if (!await WaitForAsync(all) || list.Rows.Count != 4 ||
            !await WaitForAsync("document.getElementById('status')?.textContent.includes('Offline world map') && !!document.querySelector('.leaflet-hfWorld-pane canvas')")) return false;

        contactSearch.Text = "  vk2  ";
        if (list.Rows.Count != 1 || list.Rows[0].Cells[0].Value as string != "VK2ABC") return false;
        contactSearch.Text = "io86";
        if (list.Rows.Count != 1 || list.Rows[0].Cells[0].Value as string != "G1XYZ") return false;
        contactSearch.Text = "no match";
        if (list.Rows.Count != 0) return false;
        contactSearch.Clear();
        if (list.Rows.Count != 4 || !await WaitForAsync(all)) return false;

        var target = list.Rows.Cast<DataGridViewRow>().Single(row => (string?)row.Cells[0].Value == "G1XYZ");
        var australian = list.Rows.Cast<DataGridViewRow>().Single(row => (string?)row.Cells[0].Value == "VK2ABC");
        if (list.Columns["hfLinkCommandContact"] is not DataGridViewCheckBoxColumn { ReadOnly: false } command ||
            target.Cells[command.Index].Value is not false || australian.Cells[command.Index].Value is not false) return false;
        target.Cells[command.Index].Value = true;
        var preference = new HfLink(Path.Combine(dataDirectory, "hflink-native.sqlite3"));
        if (target.Cells[command.Index].Value is not true || australian.Cells[command.Index].Value is not false ||
            !preference.Js8CommandContacts().SetEquals(["G1XYZ"])) return false;
        target.Cells[command.Index].Value = false;
        if (preference.Js8CommandContacts().Count != 0) return false;
        if (ReferenceEquals(list.CurrentCell, target.Cells[0]))
            list.CurrentCell = list.Rows.Cast<DataGridViewRow>().First(row => row != target).Cells[0];
        list.CurrentCell = target.Cells[0];
        if (view.Controls.Find("hfLinkContactHistory", true).SingleOrDefault() is not Label history ||
            !history.Text.StartsWith("G1XYZ · Heard", StringComparison.Ordinal) ||
            !history.Text.Contains("Last receipt speed", StringComparison.Ordinal) ||
            view.Controls.Find("hfLinkCheckRadio", true).SingleOrDefault() is not Button) return false;
        if (!await WaitForAsync("document.querySelectorAll('.hf-contact-marker').length===3 && document.getElementById('position')?.textContent.includes('G1XYZ · IO86 · Scotland') && document.querySelector('.leaflet-tooltip')?.textContent.includes('G1XYZ')"))
            return false;

        if (!await WaitForAsync("[...document.querySelectorAll('.hf-country-label')].some(label => label.textContent === 'Scotland')")) return false;
        if (map.CoreWebView2 is not { } web) return false;
        const string onlineTileFilter = "https://tile.openstreetmap.org/*";
        int tileRequests = 0;
        web.AddWebResourceRequestedFilter(onlineTileFilter, CoreWebView2WebResourceContext.Image, CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += (_, args) =>
        {
            if (!args.Request.Uri.StartsWith("https://tile.openstreetmap.org/", StringComparison.Ordinal)) return;
            tileRequests++;
            args.Response = web.Environment.CreateWebResourceResponse(null, 503, "Test map provider unavailable", "");
        };
        const string switchMap = "document.getElementById('basemap-toggle').click()";
        if (tileRequests != 0) return false;
        await web.ExecuteScriptAsync(switchMap);
        if (!await WaitForAsync("document.getElementById('basemap-toggle').textContent==='Offline map' && document.getElementById('status').textContent.includes('online tiles are unavailable') && document.getElementById('position').textContent.includes('G1XYZ · IO86 · Scotland')") ||
            tileRequests == 0) return false;
        await web.ExecuteScriptAsync(switchMap);
        if (!await WaitForAsync("document.getElementById('basemap-toggle').textContent==='Online map' && document.getElementById('status').textContent==='Offline world map' && !document.querySelector('img[src^=\"https://tile.openstreetmap.org/\"]')")) return false;

        list.CurrentCell = australian.Cells[0];
        if (!history.Text.StartsWith("VK2ABC · Heard", StringComparison.Ordinal)) return false;
        if (!await WaitForAsync("document.getElementById('position')?.textContent.includes('VK2ABC · QF46 · Australia')")) return false;
        list.CurrentCell = list.Rows.Cast<DataGridViewRow>().Single(row => (string?)row.Cells[0].Value == "G3XYZ").Cells[0];
        if (!await WaitForAsync("document.getElementById('position')?.textContent.includes('G3XYZ · no Maidenhead locator')")) return false;
        showAll.PerformClick();
        return await WaitForAsync(all);
    }

    private async Task ReturnToRadioAsync()
    {
        if (_hfLinkView is null || _hidingHfLink) return;
        if (_hfLinkWindow is not null)
        {
            DockHfLinkWindow(showView: true);
            return;
        }
        _hidingHfLink = true;
        try
        {
            await _hfLinkView.LeaveViewAsync();
            if (_closing) return;
            _hfLinkView.Hide();
            ShowMeshWorkspace();
            _hfLinkView.SetViewLayout("Back to radio", split: false);
            _web.Focus();
        }
        finally { _hidingHfLink = false; }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F11 && _hfLinkWindow is null && _hfLinkView?.Visible == true)
        {
            ToggleFullScreen();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RestoreAndActivate()
    {
        if (IsDisposed) return;
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
            if (_fullscreen) Bounds = Screen.FromControl(this).Bounds;
        }
        Activate();
    }

    private void ToggleFullScreen()
    {
        if (!_fullscreen)
        {
            _previousBorder = FormBorderStyle;
            _previousState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
            _previousBounds = _previousState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var screenBounds = Screen.FromControl(this).Bounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screenBounds;
            _fullscreen = true;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = _previousBorder;
            Bounds = _previousBounds;
            WindowState = _previousState;
            _fullscreen = false;
        }
    }

    private void EnsureExperimental()
    {
        if (!_experimentalRadio) throw new InvalidOperationException("Radio connections are disabled in this development preview.");
    }

    private void EnsureSingleBoard()
    {
        if (_boards.Count > 1) throw new InvalidOperationException("Disconnect the other boards before restoring a backup.");
    }

    private void EnsureBackupRestoreReady(bool appBackup)
    {
        if (appBackup && _boards.Count != 0)
            throw new InvalidOperationException("Disconnect all boards before restoring a full app backup.");
        EnsureSingleBoard();
        if (_firmwareDialog?.IsBusy == true || _downloads?.Status.Status == "running")
            throw new InvalidOperationException("Wait for firmware flashing and map downloads to finish before restoring a backup.");
    }

    private async Task LoadOfflineMapAsync()
    {
        string mapConfig = Path.Combine(_dataDirectory, "offline-map.json");
        if (!File.Exists(mapConfig)) return;
        try
        {
            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(mapConfig));
            _offlineMap.Select(saved.RootElement.GetProperty("path").GetString()!);
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or InvalidOperationException or
            KeyNotFoundException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    private static Dictionary<string, string> Storage(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid app storage.");
        var result = JsonSerializer.Deserialize<Dictionary<string, string>>(value.GetRawText()) ?? throw new InvalidDataException("Invalid app storage.");
        foreach (string key in result.Keys.Where(key => key == "rcc6-session" || key == "rcc6-radio-owner" || key.StartsWith("rcc6-session:", StringComparison.Ordinal) || key.StartsWith("rcc6-radio-owner:", StringComparison.Ordinal)).ToArray()) result.Remove(key);
        return result;
    }

    private static JsonElement? OptionalRadio(JsonElement args, int index) => args.GetArrayLength() > index && args[index].ValueKind != JsonValueKind.Null ? args[index].Clone() : null;

    private async Task<string> SaveRecoveryAsync(Dictionary<string, string> storage, string password, JsonElement? radio)
    {
        string folder = Path.Combine(_dataDirectory, "recovery-backups"); Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N") + ".mccfull");
        var archive = BackupSnapshot.Create(_dataDirectory, storage, _credentials.ListSaved(), radio);
        await WriteAtomicAsync(path, BackupEnvelope.Encrypt(archive, password));
        return path;
    }

    private static async Task WriteAtomicAsync(string path, byte[] data)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough))
            { await file.WriteAsync(data); file.Flush(flushToDisk: true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task<object> ConnectAsync(string kind, string address, Func<Task<ICompanionBoard>> connect)
    {
        var registry = kind == "serial" ? _serialProfiles : _profiles;
        var profile = registry.List().FirstOrDefault(p => p.Kind == kind && p.Address == address) ?? registry.Add(kind, address, $"Board {_profiles.List().Count + _serialProfiles.List().Count + 1}");
        if (_boards.ContainsKey(profile.Id)) throw new InvalidOperationException("This board is already connected.");
        var board = await connect();
        await _sessions.AddAsync(profile.Id, board);
        try { _server!.AddBoard(profile.Id, board); _boards.Add(profile.Id, board); _connectedProfiles.Add(profile.Id, profile); }
        catch { _server?.RemoveBoard(profile.Id); _boards.Remove(profile.Id); _connectedProfiles.Remove(profile.Id); await _sessions.RemoveAsync(profile.Id); throw; }
        return new { id = profile.Id };
    }
}

internal sealed class SyntheticBoard(string message, Func<bool>? canDeliver = null) : ICompanionBoard
{
    public FrameQueue Received { get; } = new();
    public bool Connected => true;
    private static readonly byte[] ChannelKey = Convert.FromHexString("8b3387e9c5cdea6ac9e5edbaa115cd72");
    private const byte ChannelPathLength = 0x42;
    private bool _messageSent;
    private byte[]? _importedContact;

    private static byte[] CaptureChannelPacket(uint timestamp, byte[] text)
    {
        byte[] plain = new byte[(5 + text.Length + 15) / 16 * 16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(plain, timestamp);
        text.CopyTo(plain, 5);
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = ChannelKey;
        byte[] encrypted = aes.EncryptEcb(plain, System.Security.Cryptography.PaddingMode.None);
        byte[] macKey = new byte[32];
        ChannelKey.CopyTo(macKey, 0);
        byte[] mac = System.Security.Cryptography.HMACSHA256.HashData(macKey, encrypted);
        byte channelHash = System.Security.Cryptography.SHA256.HashData(ChannelKey)[0];
        return [0x88, 28, 160, 0x15, ChannelPathLength, 0x12, 0x34, 0xAB, 0xCD, channelHash, mac[0], mac[1], .. encrypted];
    }

    public async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        byte[] request = payload.ToArray();
        if (request[0] == 10 && canDeliver is not null)
        {
            for (int attempt = 0; attempt < 100 && !canDeliver(); attempt++) await Task.Delay(100, cancellationToken);
            if (!canDeliver()) throw new TimeoutException("Synthetic startup did not become ready.");
        }
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        switch (request[0])
        {
            case 1:
                writer.Write((byte)5); writer.Write((byte)1); writer.Write((byte)20); writer.Write((byte)22);
                writer.Write(Enumerable.Repeat((byte)7, 32).ToArray()); writer.Write(0); writer.Write(0); writer.Write(new byte[3]); writer.Write((byte)0);
                writer.Write((uint)869618); writer.Write((uint)62500); writer.Write((byte)8); writer.Write((byte)5); writer.Write(Encoding.UTF8.GetBytes("Synthetic radio\0")); break;
            case 22:
                writer.Write((byte)13); writer.Write((byte)3); writer.Write(new byte[6]); writer.Write(new byte[12]); writer.Write(Encoding.UTF8.GetBytes("Synthetic\0")); break;
            case 5: writer.Write((byte)9); writer.Write((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()); break;
            case 4:
                if (_importedContact is { } contact)
                {
                    Received.Enqueue([2, 1, 0, 0, 0]);
                    Received.Enqueue(contact);
                }
                writer.Write((byte)4); writer.Write((uint)0); break;
            case 9 when request.Length == 144:
                _importedContact = [3, .. request.AsSpan(1), 0, 0, 0, 0];
                writer.Write((byte)0); break;
            case 20: writer.Write((byte)12); writer.Write((ushort)4000); break;
            case 31 when request.Length > 1 && request[1] == 0:
                writer.Write((byte)18); writer.Write((byte)0); var name = new byte[32]; Encoding.UTF8.GetBytes("Public").CopyTo(name, 0); writer.Write(name); writer.Write(ChannelKey); break;
            case 10 when !_messageSent:
                _messageSent = true;
                uint timestamp = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                byte[] text = Encoding.UTF8.GetBytes("Synthetic: " + message);
                Received.Enqueue(CaptureChannelPacket(timestamp, text));
                Received.Enqueue([0x83]);
                writer.Write((byte)8); writer.Write((byte)0); writer.Write(ChannelPathLength); writer.Write((byte)0);
                writer.Write(timestamp); writer.Write(text); break;
            case 10: writer.Write((byte)10); break;
            default: writer.Write((byte)1); writer.Write((byte)1); break;
        }
        Received.Enqueue(output.ToArray());
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class PreviewCredentials : ICredentialStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), string> _items = new();
    public string? Get(string scope, string key) => _items.GetValueOrDefault((scope, key));
    public void Put(string scope, string key, string value) => _items[(scope, key)] = value;
    public void Delete(string scope, string key) => _items.TryRemove((scope, key), out _);
    public IReadOnlyDictionary<string, string> ListSaved(string? scope = null, string? key = null) => _items.Where(item => (scope is null || item.Key.Item1 == scope) && (key is null || item.Key.Item2 == key)).ToDictionary(item => item.Key.Item1 + "/" + item.Key.Item2, item => item.Value);
}
