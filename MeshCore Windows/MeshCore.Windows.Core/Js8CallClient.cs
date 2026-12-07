using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MeshCore.Windows.Core;

public sealed record Js8BroadcastSchedule(string Text, int Minutes = 15)
{
    public Js8BroadcastSchedule Validate(string publicGroup)
    {
        if (Minutes is < 1 or > 360) throw new ArgumentException("Choose a repeat interval of 1 to 360 minutes.");
        string normalized = Text?.Trim().ToUpperInvariant() ?? "";
        _ = Js8CallClient.Compose(publicGroup, normalized, publicMessage: true);
        return this with { Text = normalized };
    }
}

public sealed record Js8LinkSettings(int Port = 2442, string PublicGroup = "@ALLCALL", string Relay = "", Js8StationSettings? Station = null,
    Js8BroadcastSchedule? BroadcastSchedule = null, int HeartbeatMinutes = 15, bool RetryOnHeartbeat = false,
    bool ShowWaterfall = true, bool HideHeartbeats = false)
{
    public Js8LinkSettings Validate()
    {
        if (HeartbeatMinutes is < 1 or > 360) throw new ArgumentException("Choose a heartbeat interval of 1 to 360 minutes.");
        string group = PublicGroup?.Trim().ToUpperInvariant() ?? "";
        if (Port is < 1 or > 65535 || !Regex.IsMatch(group, @"\A@[A-Z0-9/]{1,8}\z") ||
            group is "@HB" or "@APRSIS")
            throw new ArgumentException("Enter the JS8Call TCP port and an open JS8Call group such as @ALLCALL.");
        return this with { PublicGroup = group, Relay = string.IsNullOrWhiteSpace(Relay) ? "" : HfStation.Call(Relay),
            Station = Station?.Validate(), BroadcastSchedule = BroadcastSchedule?.Validate(group) };
    }
}

public enum Js8CatRadio { YaesuFt450, IcomIc7610, Hamlib }
public enum HfReceiveChannel { Mix, Left, Right }

public sealed record Js8StationSettings(string Callsign, string Grid, string Input, string Output, string Ptt,
    string SerialPort, decimal TxDelay, int Speed, int Offset, bool AutoReply,
    int DialHz = 14_078_000, string CatPort = "", int CatBaud = 4800, int TxAudioAttenuationDb = 0, string Info = "",
    Js8CatRadio CatRadio = Js8CatRadio.YaesuFt450, int CiVAddress = 0x98, HfReceiveChannel ReceiveChannel = HfReceiveChannel.Mix, int HamlibModel = 0, bool AutoCommandSpeed = false, bool MultiDecode = false,
    bool DisableCatFlowControl = false)
{
    public const int InfoLimit = 24;

    public Js8StationSettings Validate()
    {
        string callsign = HfStation.Call(Callsign ?? "");
        string grid = Grid?.Trim().ToUpperInvariant() ?? "";
        string serial = SerialPort?.Trim().ToUpperInvariant() ?? "";
        string cat = CatPort?.Trim().ToUpperInvariant() ?? "";
        string info = Info?.Trim().ToUpperInvariant() ?? "";
        if (info.Length > InfoLimit || !Regex.IsMatch(info, @"\A[A-Z0-9 .,?!/@+()\-']*\z"))
            throw new ArgumentException($"Enter up to {InfoLimit} characters of station information using common JS8 punctuation.");
        if (!Regex.IsMatch(grid, @"\A[A-R]{2}[0-9]{2}(?:[A-X]{2})?\z"))
            throw new ArgumentException("Enter a four- or six-character Maidenhead grid locator.");
        if (!IsAudioEndpoint(Input) || !IsAudioEndpoint(Output))
            throw new ArgumentException("Choose the radio's receive and transmit audio devices.");
        if (Ptt is not ("VOX" or "RTS" or "DTR" or "CAT") || (Ptt is "RTS" or "DTR" && !IsComPort(serial)))
            throw new ArgumentException("Choose VOX, CAT, or RTS/DTR with a Windows COM port.");
        if ((cat.Length > 0 && !IsComPort(cat)) || ((Ptt == "CAT" || CatRadio != Js8CatRadio.YaesuFt450) && cat.Length == 0) ||
            (Ptt is "RTS" or "DTR" && cat == serial))
            throw new ArgumentException("Select a valid CAT COM port for your radio. RTS or DTR PTT needs a separate port when CAT is enabled.");
        if (!Enum.IsDefined(ReceiveChannel)) throw new ArgumentException("Choose a receive audio channel.");
        if (!Enum.IsDefined(CatRadio) || CiVAddress is < 1 or > 0xEF or 0xE0)
            throw new ArgumentException("Check the CAT radio model and CI-V address.");
        if (CatRadio == Js8CatRadio.Hamlib && HamlibModel < 1000)
            throw new ArgumentException("Select a Hamlib radio model.");
        if (DialHz is < 100_000 or > 56_000_000 ||
            (CatBaud is not (4800 or 9600 or 19200 or 38400) &&
             !(CatRadio == Js8CatRadio.IcomIc7610 && CatBaud == 115200) &&
             !(CatRadio == Js8CatRadio.Hamlib && CatBaud is 0 or 1200 or 2400 or 57600 or 115200 or 230400)))
            throw new ArgumentException("Check the dial frequency and CAT baud rate.");
        if (TxAudioAttenuationDb is < 0 or > 45) throw new ArgumentException("Choose TX audio attenuation between 0 and 45 dB.");
        if (TxDelay is < 0.1m or > 2m || Speed is not (0 or 1 or 2 or 4 or 8) || Offset is < 100 or > 3500)
            throw new ArgumentException("Check the JS8 transmission delay, speed and audio offset.");
        return this with { Callsign = callsign, Grid = grid, SerialPort = Ptt is "RTS" or "DTR" ? serial : "", CatPort = cat, Info = info };
    }

    private static bool IsComPort(string value) => Regex.IsMatch(value, @"\ACOM[1-9][0-9]{0,3}\z");
    private static bool IsAudioEndpoint(string? value) =>
        value is not null && value.Length <= 150 && Regex.IsMatch(value, @"\A\{[0-9.]+\}\.\{[A-Fa-f0-9-]+\}\z");
}

public readonly record struct Js8ApiMessage(string Type, string Value, JsonElement Params);
public sealed record Js8Received(string From, string To, string Text, string Command, DateTimeOffset Time, int? Snr, int? Speed = null);

public sealed class Js8CallClient : IDisposable
{
    private readonly TcpClient _socket = new();
    private readonly SemaphoreSlim _write = new(1);
    private long _requestId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public async Task ConnectAsync(int port, CancellationToken stop)
    {
        await _socket.ConnectAsync(IPAddress.Loopback, port, stop);
        var stream = _socket.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
    }

    public long ReserveRequestId() => Interlocked.Increment(ref _requestId);

    public async Task RequestAsync(string type, string value, CancellationToken stop, int? dialHz = null, long? requestId = null)
    {
        var writer = _writer ?? throw new InvalidOperationException("Connect to JS8Call first.");
        long id = requestId ?? ReserveRequestId();
        object parameters = dialHz is { } dial ? new { _ID = id, DIAL = dial } : new { _ID = id };
        string line = JsonSerializer.Serialize(new { type, value, @params = parameters });
        await _write.WaitAsync(stop);
        try
        {
            await writer.WriteLineAsync(line.AsMemory(), stop);
            await writer.FlushAsync(stop);
        }
        finally { _write.Release(); }
    }

    public async Task<Js8ApiMessage> ReadAsync(CancellationToken stop)
    {
        var reader = _reader ?? throw new InvalidOperationException("Connect to JS8Call first.");
        while (await reader.ReadLineAsync(stop) is { } line)
        {
            if (line.Length == 0) continue;
            if (line.Length > 4_000_000) throw new InvalidDataException("JS8Call returned an oversized API response.");
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && Text(root, "type") is { Length: > 0 } type)
                return new(type, Text(root, "value"), root.TryGetProperty("params", out var parameters) ? parameters.Clone() : default);
        }
        throw new IOException("JS8Call closed its API connection.");
    }

    public static string Compose(string destination, string text, bool publicMessage, string? relay = null)
    {
        destination = publicMessage ? new Js8LinkSettings(PublicGroup: destination).Validate().PublicGroup : HfStation.Call(destination);
        string body = text.Trim().ToUpperInvariant();
        if (body.Length is < 1 or > 180 || !Regex.IsMatch(body, @"\A[A-Z0-9 .,?!/@+()\-']+\z"))
            throw new ArgumentException("Enter up to 180 characters using letters, numbers, spaces and common JS8 punctuation.");
        if (relay is not null) return $"{HfStation.Call(relay)} MSG TO:{destination} {body}";
        // An extra space makes JS8Call encode the body as plain text, even if it starts with a command verb.
        return publicMessage ? $"{destination}  {body}" : $"{destination} MSG {body}";
    }

    public static string ComposeCq(string grid)
    {
        grid = Maidenhead.Normalize(grid);
        if (grid.Length < 4) throw new ArgumentException("Set a Maidenhead grid locator before calling CQ.");
        return $"CQ CQ CQ {grid[..4]}";
    }

    public static string ComposeCqReply(string destination, int snr, Js8StationSettings station)
    {
        string call = HfStation.Call(destination);
        string report = snr.ToString("+00;-00;+00", CultureInfo.InvariantCulture);
        string body = $"TU 4 CQ SNR {report} GRID {station.Grid}";
        if (station.Info.Length > 0) body += $" {station.Info}";
        // A directed free-text reply is received in JS8Call without requesting a message ACK.
        return $"{call}  {body}";
    }

    public static bool IsHeartbeatAnnouncement(string recipient, string body) =>
        recipient is "@HB" or "@ALLCALL" &&
        Regex.IsMatch(body, @"\A(?:HEARTBEAT|HB)(?:\s+[A-R]{2}[0-9]{2}(?:[A-X]{2})?)?\z");

    public static string ComposeHeartbeat(string callsign, string grid)
    {
        callsign = HfStation.Call(callsign);
        grid = Maidenhead.Normalize(grid);
        if (grid.Length < 4) throw new ArgumentException("Set a Maidenhead grid locator before sending heartbeats.");
        return $"{callsign}: HEARTBEAT {grid[..4]}";
    }

    public static string RelayQuery(string relay, int? id = null) => id is null
        ? $"{HfStation.Call(relay)} QUERY MSGS"
        : id > 0 ? $"{HfStation.Call(relay)} QUERY MSG {id.Value.ToString(CultureInfo.InvariantCulture)}"
        : throw new ArgumentOutOfRangeException(nameof(id));

    public static Js8Received? DecodeReceived(JsonElement fields, string? liveValue = null)
    {
        if (!TryCall(Text(fields, "FROM"), out string call)) return null;
        string to = Text(fields, "TO").Trim().ToUpperInvariant();
        string command = Text(fields, "CMD").Trim().ToUpperInvariant();
        string text = Text(fields, "TEXT");
        if (liveValue is not null)
        {
            if (text.Length == 0) text = liveValue;
            string sender = $"{call}: ";
            if (text.StartsWith(sender, StringComparison.OrdinalIgnoreCase)) text = text[sender.Length..];
            text = text.Trim().TrimEnd('♢', '♦', '…').TrimEnd();
            if (to.Length > 0 && (text.Equals(to, StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith(to + " ", StringComparison.OrdinalIgnoreCase)))
            {
                text = text[to.Length..].TrimStart();
                if (text.Equals(command, StringComparison.OrdinalIgnoreCase)) text = "";
                else if (command.Length > 0 && text.StartsWith(command + " ", StringComparison.OrdinalIgnoreCase))
                    text = text[(command.Length + 1)..];
            }
        }
        return new(call, to, text.Trim(), command, Time(fields), Number(fields, "SNR"), Number(fields, "SPEED"));
    }

    public static string Text(JsonElement fields, string name) =>
        fields.ValueKind == JsonValueKind.Object && fields.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    public static int? Number(JsonElement fields, string name) =>
        fields.ValueKind == JsonValueKind.Object && fields.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int result) ? result : null;

    public static DateTimeOffset Time(JsonElement fields)
    {
        if (fields.ValueKind == JsonValueKind.Object && fields.TryGetProperty("UTC", out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long milliseconds) && milliseconds is > 0 and < 253402300799999)
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        return DateTimeOffset.TryParse(Text(fields, "UTC"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var result) ? result : DateTimeOffset.UtcNow;
    }

    public static bool TryCall(string value, out string callsign)
    {
        try { callsign = HfStation.Call(value); return true; }
        catch (ArgumentException) { callsign = ""; return false; }
    }

    public void Dispose()
    {
        _socket.Dispose();
        _reader?.Dispose();
        // All API requests explicitly flush their output. Closing the socket discards any partial request.
    }
}
