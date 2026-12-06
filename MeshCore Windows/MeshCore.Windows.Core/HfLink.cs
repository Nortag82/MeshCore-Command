using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MeshCore.Windows.Core;

public enum HfStatus { AwaitingApproval, Sending, Sent, Delivered, Unconfirmed, Failed, Cancelled, Received, Submitted }
public sealed record HfMessage(Guid Id, string From, string To, string Text, string Requester, string RequesterCall,
    DateTimeOffset Created, DateTimeOffset Updated, bool Incoming, bool Simulated, HfStatus Status, string Detail = "",
    Guid Attempt = default, DateTimeOffset? Sent = null, DateTimeOffset? Delivered = null,
    HfMessageFormat Format = HfMessageFormat.HfLink, bool Unread = false, int? Js8DialHz = null, string? Js8AckPeer = null,
    string? Js8DeliveryId = null, bool Js8HeartbeatRetried = false, bool Js8Fragmented = false, int? Js8ReceiptSpeed = null, int? Js8DecodeSpeed = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanResendJs8 => !Incoming && Format == HfMessageFormat.Js8Direct &&
        Status is HfStatus.Submitted or HfStatus.Unconfirmed or HfStatus.Failed;
}
public sealed record HfInboxUnread(int Count = 0, HfMessage? Latest = null);
public sealed record HfAudit(DateTimeOffset Time, string Actor, string Event, Guid? Message);
public sealed record HfHeardStation(string Callsign, DateTimeOffset LastHeard, HfMessageFormat LastFormat, bool Simulated, string Grid = "");
public sealed record Js8BandDecode(DateTimeOffset Time, int? Dial, int Offset, int? Snr, string Text, int? Bits = null, int? Speed = null, bool Directed = false)
{
    internal string Key => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(FormattableString.Invariant($"{Time.ToUnixTimeMilliseconds()}\n{Dial}\n{Offset}\n{Text.Trim()}"))));
}
public sealed record Js8HeartbeatReply(string Callsign, DateTimeOffset Time);
public sealed record Js8Drafts(string Destination = "", string Direct = "", string Broadcast = "");

public sealed partial class HfLink
{
    private const string Operator = "local operator";
    internal const string DatabaseName = "hflink-native.sqlite3";
    internal const string ContactFormatPrefix = "contact-format:";
    internal const string Js8SettingsKey = "js8call-settings";
    internal const string Js8DraftsKey = "js8call-drafts";
    internal const string Js8CommandContactsKey = "js8-command-contacts";
    private const string HeardStationsSeeded = "heard-stations-seeded";
    private readonly string _connection;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _modem = new(1);
    private readonly Func<HfStation, HfSimulation, IHfModem> _adapter;
    private readonly bool? _stationSimulation;

    public HfLink(string path, Func<HfStation, HfSimulation, IHfModem>? adapter = null, Action<HfModemStatus>? report = null,
        bool? stationSimulation = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        _adapter = adapter ?? ((station, simulation) => station.Simulation ? new MockHfModem(simulation, report) : new MercuryHfModem(report));
        _stationSimulation = stationSimulation;
        using var db = Open();
        InitializeDatabase(db);
        SeedHeardStations(db);
        foreach (var message in ReadAll<HfMessage>(db, "messages").Where(m => m.Status == HfStatus.Sending ||
            m.Status == HfStatus.Sent && m.Format == HfMessageFormat.HfLink))
            SetStatus(db, message, HfStatus.Unconfirmed, "Previous session ended before delivery was confirmed.", "system");
    }

    internal static void InitializeDatabase(SqliteConnection db) =>
        Execute(db, """
            CREATE TABLE IF NOT EXISTS settings (id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS messages (id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS js8_command_parts (id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS js8_band (id TEXT PRIMARY KEY, time_ms INTEGER NOT NULL, value TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS js8_band_time ON js8_band(time_ms DESC);
            CREATE TABLE IF NOT EXISTS deleted_incoming (id TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS audit (id INTEGER PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS heard_stations (
                callsign TEXT NOT NULL, simulated INTEGER NOT NULL, last_heard INTEGER NOT NULL, format INTEGER NOT NULL,
                PRIMARY KEY (callsign, simulated));
            """);

    private static void SeedHeardStations(SqliteConnection db)
    {
        if (Read<bool>(db, "settings", HeardStationsSeeded)) return;
        var messages = ReadAll<HfMessage>(db, "messages").Where(message => message.Incoming)
            .GroupBy(message => (message.From, message.Simulated))
            .Select(group => group.MaxBy(message => message.Created)!).ToArray();
        using var transaction = db.BeginTransaction();
        foreach (var message in messages)
        {
            string callsign;
            try { callsign = HfStation.Call(message.From); }
            catch (ArgumentException) { continue; }
            RememberStation(db, new(callsign, message.Created, message.Format, message.Simulated), transaction);
        }
        Write(db, "settings", HeardStationsSeeded, true, transaction);
        transaction.Commit();
    }

    public Js8LinkSettings Js8Settings()
    {
        lock (_gate)
        {
            using var db = Open();
            return Read<Js8LinkSettings>(db, "settings", Js8SettingsKey) ?? new();
        }
    }

    public void SaveJs8Settings(Js8LinkSettings settings)
    {
        settings = settings.Validate();
        lock (_gate)
        {
            using var db = Open();
            Write(db, "settings", Js8SettingsKey, settings);
        }
    }

    public Js8Drafts LoadJs8Drafts()
    {
        lock (_gate)
        {
            using var db = Open();
            return Read<Js8Drafts>(db, "settings", Js8DraftsKey) ?? new();
        }
    }

    public void SaveJs8Drafts(Js8Drafts drafts)
    {
        lock (_gate)
        {
            using var db = Open();
            Write(db, "settings", Js8DraftsKey, drafts);
        }
    }

    public IReadOnlySet<string> Js8CommandContacts()
    {
        lock (_gate)
        {
            using var db = Open();
            return ReadCommandContacts(db);
        }
    }

    public void SetJs8CommandContact(string callsign, bool enabled)
    {
        callsign = HfStation.Call(callsign);
        lock (_gate)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            var contacts = ReadCommandContacts(db, transaction);
            if (enabled ? contacts.Add(callsign) : contacts.Remove(callsign))
                Write(db, "settings", Js8CommandContactsKey, contacts.Order(StringComparer.Ordinal).ToArray(), transaction);
            transaction.Commit();
        }
    }

    private static HashSet<string> ReadCommandContacts(SqliteConnection db, SqliteTransaction? transaction = null) =>
        new(Read<string[]>(db, "settings", Js8CommandContactsKey, transaction) ?? [], StringComparer.Ordinal);

    public bool SaveJs8BandDecode(Js8BandDecode decode)
    {
        lock (_gate)
        {
            using var db = Open();
            return SaveJs8BandDecode(db, decode);
        }
    }

    internal static bool SaveJs8BandDecode(SqliteConnection db, Js8BandDecode decode, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO js8_band (id,time_ms,value) VALUES ($id,$time,$value) ON CONFLICT(id) DO UPDATE SET value=excluded.value WHERE json_extract(js8_band.value,'$.Bits') IS NULL AND json_extract(excluded.value,'$.Bits') IS NOT NULL";
        command.Parameters.AddWithValue("$id", decode.Key);
        command.Parameters.AddWithValue("$time", decode.Time.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(decode));
        return command.ExecuteNonQuery() > 0;
    }

    public IReadOnlyList<Js8BandDecode> LoadJs8BandActivity(int limit)
    {
        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = "SELECT value FROM js8_band ORDER BY time_ms DESC, rowid DESC LIMIT $limit";
            query.Parameters.AddWithValue("$limit", limit);
            using var rows = query.ExecuteReader();
            var decodes = new List<Js8BandDecode>();
            while (rows.Read())
                decodes.Add(JsonSerializer.Deserialize<Js8BandDecode>(rows.GetString(0))!);
            return decodes;
        }
    }

    public IReadOnlyList<Js8HeartbeatReply> Js8HeartbeatReplies(string? destination)
    {
        if (!Js8CallClient.TryCall(destination ?? "", out string call)) return [];
        var report = new Regex($@"\A([A-Z0-9/]+):\s*{Regex.Escape(call)}\s+(?:HEARTBEAT|HB)\s+SNR\s+[+-][0-9]{{2}}(?:\s+MSG\s+ID\s+[0-9]+)?\s*[♢♦]?\s*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT time_ms, json_extract(value, '$.Text') FROM js8_band
                WHERE (json_extract(value, '$.Directed') = 1 OR (json_extract(value, '$.Bits') & 3) = 3)
                  AND upper(json_extract(value, '$.Text')) LIKE $report
                ORDER BY time_ms, rowid
                """;
            query.Parameters.AddWithValue("$report", $"%: {call} %SNR %");
            using var rows = query.ExecuteReader();
            var replies = new List<Js8HeartbeatReply>();
            var previous = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            while (rows.Read())
            {
                var match = report.Match(rows.GetString(1));
                if (!match.Success || !Js8CallClient.TryCall(match.Groups[1].Value, out string from) || from == call) continue;
                var time = DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(0));
                // The JS8Call API can report the same frame through both RX.ACTIVITY and RX.DIRECTED.
                if (previous.TryGetValue(from, out var last) && time - last <= TimeSpan.FromSeconds(3)) continue;
                previous[from] = time;
                replies.Add(new(from, time));
            }
            return replies;
        }
    }

    public void HearJs8Stations(IEnumerable<HfHeardStation> contacts)
    {
        lock (_gate)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            foreach (var contact in contacts) RememberStation(db, contact, transaction);
            transaction.Commit();
        }
    }

    private static Guid Js8IncomingId(Js8Received received, string? deliveryId)
    {
        string identity = deliveryId is null
            ? $"{received.From}\n{received.To}\n{received.Time.ToUnixTimeSeconds()}\n{received.Text}"
            : $"{received.From}\n{received.To}\nHFLC1 {deliveryId}";
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
    }

    public HfMessage? RecordJs8Received(Js8Received received, HfMessageFormat format, bool unread = false, string? deliveryId = null)
    {
        var id = Js8IncomingId(received, deliveryId);
        lock (_gate)
        {
            using var db = Open();
            string key = IncomingKey(false, received.To, received.From, id);
            using var deleted = db.CreateCommand();
            deleted.CommandText = "SELECT 1 FROM deleted_incoming WHERE id=$id";
            deleted.Parameters.AddWithValue("$id", key);
            if (deleted.ExecuteScalar() is not null || Read<HfMessage>(db, "messages", key) is not null) return null;
            var message = new HfMessage(id, received.From, received.To, received.Text, "", "", received.Time,
                DateTimeOffset.UtcNow, true, false, HfStatus.Received, Format: format, Unread: unread && format == HfMessageFormat.Js8Direct,
                Js8DeliveryId: deliveryId, Js8DecodeSpeed: received.Speed);
            Write(db, "messages", key, message);
            return message;
        }
    }

    public bool HasJs8Delivery(Js8Received received, string deliveryId)
    {
        lock (_gate)
        {
            using var db = Open();
            string key = IncomingKey(false, received.To, received.From, Js8IncomingId(received, deliveryId));
            return Read<HfMessage>(db, "messages", key) is { } saved &&
                saved.Js8DeliveryId == deliveryId && saved.Text == received.Text;
        }
    }

    public HfMessage? Js8HeartbeatRetryCandidate(string from, string to, int dialHz, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var db = Open();
            return FindJs8HeartbeatRetry(db, from, to, dialHz, now);
        }
    }

    private static HfMessage? FindJs8HeartbeatRetry(SqliteConnection db, string from, string to, int dialHz, DateTimeOffset now)
    {
        using var query = db.CreateCommand();
        query.CommandText = """
            SELECT value FROM messages
            WHERE json_extract(value, '$.Incoming') = 0
                AND json_extract(value, '$.Format') IN ($direct, $relay)
                AND json_extract(value, '$.Js8DeliveryId') IS NULL
                AND json_extract(value, '$.From') = $local
                AND COALESCE(json_extract(value, '$.Js8AckPeer'), json_extract(value, '$.To')) = $peer
                AND julianday(json_extract(value, '$.Updated')) >= julianday($earliest)
            """;
        query.Parameters.AddWithValue("$direct", (int)HfMessageFormat.Js8Direct);
        query.Parameters.AddWithValue("$relay", (int)HfMessageFormat.Js8Relay);
        query.Parameters.AddWithValue("$local", from);
        query.Parameters.AddWithValue("$peer", to);
        query.Parameters.AddWithValue("$earliest", now.AddDays(-1).ToString("O"));
        var pending = new List<HfMessage>();
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            var message = JsonSerializer.Deserialize<HfMessage>(rows.GetString(0))!;
            if (message.Status is HfStatus.Submitted or HfStatus.Sending or HfStatus.Unconfirmed &&
                (message.Js8DialHz is null || message.Js8DialHz == dialHz))
                pending.Add(message);
        }
        var recent = pending.Where(message => message.Updated >= now.AddMinutes(-15)).Take(2).ToArray();
        if (recent.Length > 1) return null;
        var eligible = pending.Where(message => message.Format == HfMessageFormat.Js8Direct &&
            message.Status == HfStatus.Submitted && !message.Js8HeartbeatRetried && message.To == to &&
            message.Js8DialHz == dialHz && message.Updated <= now.AddMinutes(-2));
        // Standard ACKs contain no message ID. Retrying a different message while
        // another could still receive an ACK would make both ACKs ambiguous.
        return recent.Length == 1 ? eligible.FirstOrDefault(message => message.Id == recent[0].Id) :
            eligible.MinBy(message => message.Created);
    }

    public async Task SubmitJs8Async(string from, string destination, string text, HfMessageFormat format, Func<Task> send,
        bool scheduled = false, int? dialHz = null, string? ackPeer = null, Guid? resend = null, string? deliveryId = null,
        bool heartbeatRetry = false, bool fragmented = false, Action<Guid>? started = null)
    {
        var now = DateTimeOffset.UtcNow;
        HfMessage message;
        lock (_gate)
        {
            using var db = Open();
            if (heartbeatRetry && (resend is null || dialHz is not int dial ||
                FindJs8HeartbeatRetry(db, from, destination, dial, now)?.Id != resend))
                throw new InvalidOperationException("This message is no longer eligible for a heartbeat retry.");
            if (resend is { } id)
            {
                message = Read<HfMessage>(db, "messages", id.ToString("D")) ?? throw new InvalidOperationException("This message is no longer available to resend.");
                if (!message.CanResendJs8 || message.From != from || message.To != destination ||
                    message.Text != text || format != HfMessageFormat.Js8Direct || message.Js8DeliveryId != deliveryId ||
                    message.Js8Fragmented != fragmented || (fragmented && message.Js8DialHz != dialHz))
                    throw new InvalidOperationException("This message is no longer available to resend.");
                message = message with { Status = HfStatus.Sending, Detail = "", Updated = now, Js8DialHz = dialHz,
                    Js8HeartbeatRetried = message.Js8HeartbeatRetried || heartbeatRetry };
            }
            else
            {
                message = new(Guid.NewGuid(), from, destination, text, Operator, from, now, now,
                    false, false, HfStatus.Sending, Format: format, Js8DialHz: dialHz, Js8AckPeer: ackPeer, Js8DeliveryId: deliveryId, Js8Fragmented: fragmented);
            }
            SaveMessage(db, message, Operator, heartbeatRetry ? "JS8 message retried on recipient heartbeat" :
                resend.HasValue ? "JS8Call resend approved" :
                scheduled ? "Scheduled JS8Call broadcast" : "JS8Call send approved");
        }
        try
        {
            started?.Invoke(message.Id);
            await send();
            if (format == HfMessageFormat.Js8CqReply)
                FinishJs8Submission(message.Id, HfStatus.Sent, "Automatic CQ reply transmitted.");
            else FinishJs8Submission(message.Id, HfStatus.Submitted, "Submitted to JS8Call for transmission.");
        }
        catch
        {
            FinishJs8Submission(message.Id, HfStatus.Unconfirmed, "The JS8Call submission could not be verified.");
            throw;
        }
    }

    private void FinishJs8Submission(Guid id, HfStatus status, string detail)
    {
        lock (_gate)
        {
            using var db = Open();
            if (Read<HfMessage>(db, "messages", id.ToString("D")) is { Status: HfStatus.Sending } message)
                SetStatus(db, message, status, detail, Operator);
        }
    }

    public HfMessage? AcknowledgeJs8(Js8Received received, int? dialHz, int? receiptSpeed = null)
    {
        if (received is not { Command: "ACK", Text.Length: 0 } || received.From == received.To) return null;
        var earliest = received.Time.AddMinutes(-15);
        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT value FROM messages
                WHERE json_extract(value, '$.Incoming') = 0
                    AND json_extract(value, '$.Format') IN ($direct, $relay)
                    AND json_extract(value, '$.Js8DeliveryId') IS NULL
                    AND json_extract(value, '$.From') = $local
                    AND COALESCE(json_extract(value, '$.Js8AckPeer'), json_extract(value, '$.To')) = $peer
                    AND julianday(json_extract(value, '$.Updated')) >= julianday($earliest)
                """;
            query.Parameters.AddWithValue("$direct", (int)HfMessageFormat.Js8Direct);
            query.Parameters.AddWithValue("$relay", (int)HfMessageFormat.Js8Relay);
            query.Parameters.AddWithValue("$local", received.To);
            query.Parameters.AddWithValue("$peer", received.From);
            query.Parameters.AddWithValue("$earliest", earliest.ToString("O"));
            HfMessage? candidate = null;
            using (var rows = query.ExecuteReader())
                while (rows.Read())
                {
                    var message = JsonSerializer.Deserialize<HfMessage>(rows.GetString(0))!;
                    if (dialHz.HasValue && message.Js8DialHz.HasValue && message.Js8DialHz != dialHz) continue;
                    if (message.Delivered >= received.Time) return null;
                    if (message.Updated > received.Time ||
                        message.Status is not (HfStatus.Submitted or HfStatus.Sending or HfStatus.Unconfirmed)) continue;
                    // Standard JS8 ACK carries callsigns but no message ID.
                    if (message.Format != HfMessageFormat.Js8Direct || candidate is not null) return null;
                    if (message.Status != HfStatus.Submitted) return null;
                    candidate = message;
                }
            return candidate is null ? null : SetStatus(db, candidate with { Delivered = received.Time, Js8ReceiptSpeed = receiptSpeed },
                HfStatus.Delivered, $"JS8 ACK received from {received.From}.", Operator);
        }
    }

    public HfMessage? AcknowledgeJs8Delivery(Js8Received received, int dialHz, string deliveryId, int? receiptSpeed = null)
    {
        if (received.From == received.To ||
            HfCommandDelivery.Parse(received) is not { Kind: "RECEIVED" } receipt || receipt.Id != deliveryId) return null;
        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT value FROM messages
                WHERE json_extract(value, '$.Incoming') = 0 AND json_extract(value, '$.Js8DeliveryId') = $id
                """;
            query.Parameters.AddWithValue("$id", deliveryId);
            HfMessage? candidate = null;
            using (var rows = query.ExecuteReader())
                while (rows.Read())
                {
                    var message = JsonSerializer.Deserialize<HfMessage>(rows.GetString(0))!;
                    if (message.Format != HfMessageFormat.Js8Direct || message.From != received.To ||
                        message.To != received.From || message.Js8DialHz != dialHz || message.Created > received.Time ||
                        message.Status is not (HfStatus.Submitted or HfStatus.Unconfirmed) &&
                            !(message.Js8Fragmented && message.Status == HfStatus.Sending)) continue;
                    if (candidate is not null) return null;
                    candidate = message;
                }
            return candidate is null ? null : SetStatus(db, candidate with { Delivered = received.Time, Js8ReceiptSpeed = receiptSpeed },
                HfStatus.Delivered, $"Command delivery receipt {deliveryId} from {received.From}.", Operator);
        }
    }

    public IReadOnlyList<HfHeardStation> HeardStations(bool simulated)
    {
        lock (_gate)
        {
            using var db = Open();
            return ReadHeardStations(db, simulated: simulated);
        }
    }

    internal static HfHeardStation[] ReadHeardStations(SqliteConnection db, SqliteTransaction? transaction = null, bool? simulated = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT callsign, simulated, last_heard, format, location.value FROM heard_stations
            LEFT JOIN settings location ON location.id = 'js8-grid:' || callsign AND simulated = 0
            WHERE $simulated IS NULL OR simulated = $simulated
            ORDER BY last_heard DESC, callsign
            """;
        command.Parameters.AddWithValue("$simulated", simulated.HasValue ? (object)simulated.Value : DBNull.Value);
        using var reader = command.ExecuteReader();
        var contacts = new List<HfHeardStation>();
        while (reader.Read())
            contacts.Add(new(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                (HfMessageFormat)reader.GetInt32(3), reader.GetBoolean(1),
                reader.IsDBNull(4) ? "" : JsonSerializer.Deserialize<string>(reader.GetString(4)) ?? ""));
        return contacts.ToArray();
    }

    internal static void RememberStation(SqliteConnection db, HfHeardStation contact, SqliteTransaction transaction)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO heard_stations (callsign, simulated, last_heard, format) VALUES ($call, $simulated, $time, $format)
            ON CONFLICT (callsign, simulated) DO UPDATE SET last_heard=excluded.last_heard, format=excluded.format
            WHERE excluded.last_heard >= heard_stations.last_heard
            """;
        command.Parameters.AddWithValue("$call", contact.Callsign);
        command.Parameters.AddWithValue("$simulated", contact.Simulated);
        command.Parameters.AddWithValue("$time", contact.LastHeard.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$format", (int)contact.LastFormat);
        if (command.ExecuteNonQuery() > 0 && !contact.Simulated && contact.Grid.Length > 0)
            Write(db, "settings", "js8-grid:" + contact.Callsign, contact.Grid, transaction);
    }

    public HfStation Station()
    {
        lock (_gate)
        {
            using var db = Open();
            return LoadStation(db);
        }
    }

    public bool FirewallSetupOffered()
    {
        lock (_gate)
        {
            using var db = Open();
            return Read<string>(db, "settings", "firewall-setup-offered") is not null;
        }
    }

    public void MarkFirewallSetupOffered()
    {
        lock (_gate)
        {
            using var db = Open();
            Write(db, "settings", "firewall-setup-offered", "yes");
        }
    }

    public string? MercuryConfigPath()
    {
        lock (_gate)
        {
            using var db = Open();
            return Read<string>(db, "settings", "mercury-config-path");
        }
    }

    public string? SaveMercuryConfig(MercurySettingsFile config, bool rememberPath = true)
    {
        lock (_gate)
        {
            using var db = Open();
            if (_modem.CurrentCount == 0) throw new InvalidOperationException("Wait for the active modem operation to finish.");
            string? backup = config.Save();
            if (rememberPath) Write(db, "settings", "mercury-config-path", config.Path);
            Record(db, Operator, "Local Mercury configuration saved");
            return backup;
        }
    }

    public void SaveStation(HfStation station)
    {
        if (!HfStation.ValidArqBandwidth(station.ArqBandwidthHz))
            throw new ArgumentException("Choose a supported Mercury ARQ bandwidth.");
        if (!MercuryBroadcast.Modes.Any(mode => mode.Index == station.BroadcastMode))
            throw new ArgumentException("Choose a supported Mercury broadcast mode.");
        if (station.UseBundledMercury) station = station with
        {
            Host = "127.0.0.1", ControlPort = 8300, DataPort = 8301, BroadcastPort = MercuryBroadcast.DefaultPort
        };
        string host = station.Host.Trim();
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Length > 253 ||
            station.ControlPort is < 1 or > 65535 || station.DataPort is < 1 or > 65535 ||
            station.BroadcastPort is < 1 or > 65535 || station.BroadcastPort == station.ControlPort || station.BroadcastPort == station.DataPort ||
            station.ControlPort == station.DataPort || station.TimeoutSeconds is < 5 or > 600)
            throw new ArgumentException("Enter a valid host, three distinct TCP ports and a timeout of 5–600 seconds.");
        station = WithStationMode(station with { Callsign = HfStation.Call(station.Callsign), Host = host });
        lock (_gate)
        {
            using var db = Open();
            if (_modem.CurrentCount == 0) throw new InvalidOperationException("Wait for the active modem operation to finish.");
            Write(db, "settings", "station", station);
            Record(db, Operator, "Station configuration saved");
        }
    }

    public HfMessageFormat ContactFormat(string destination)
    {
        destination = HfStation.Call(destination);
        lock (_gate)
        {
            using var db = Open();
            return Read<HfMessageFormat>(db, "settings", ContactFormatPrefix + destination);
        }
    }

    public (HfStation Station, string Destination) ValidateDraft(string destination, string text, HfMessageFormat format)
    {
        var station = Station();
        return (station, ValidateDraft(station, destination, text, format));
    }

    private static string ValidateDraft(HfStation station, string destination, string text, HfMessageFormat format)
    {
        string from = HfStation.Call(station.Callsign);
        destination = format == HfMessageFormat.MercuryBroadcast ? MercuryBroadcast.Destination : HfStation.Call(destination);
        switch (format)
        {
            case HfMessageFormat.HfLink: HfPacket.ValidateText(text); break;
            case HfMessageFormat.MercuryChat: HfPacket.ValidateChatText(text); break;
            case HfMessageFormat.MercuryBroadcast: MercuryBroadcast.ValidateText(from, text, station.BroadcastMode); break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
        if (from == destination) throw new ArgumentException("Choose a different destination station.");
        return destination;
    }

    public Guid Queue(string destination, string text, HfMessageFormat format = HfMessageFormat.HfLink)
    {
        lock (_gate)
        {
            using var db = Open();
            var station = LoadStation(db);
            destination = ValidateDraft(station, destination, text, format);
            string from = HfStation.Call(station.Callsign);
            var now = DateTimeOffset.UtcNow;
            if (ReadAll<HfMessage>(db, "messages").Take(200).Any(m => !m.Incoming && m.To == destination &&
                m.From == from && m.Simulated == station.Simulation && m.Format == format && m.Text == text &&
                m.Created > now.AddMinutes(-1) && m.Status != HfStatus.Cancelled))
                throw new InvalidOperationException("That message was just queued. Use Retry on the original if needed.");
            var message = new HfMessage(Guid.NewGuid(), from, destination, text, Operator, from,
                now, now, false, station.Simulation, HfStatus.AwaitingApproval, Format: format);
            using var transaction = db.BeginTransaction();
            Write(db, "messages", message.Id.ToString("D"), message, transaction);
            if (format != HfMessageFormat.MercuryBroadcast)
                Write(db, "settings", ContactFormatPrefix + destination, format, transaction);
            Record(db, Operator, "Queued for operator approval", message.Id, transaction);
            transaction.Commit();
            return message.Id;
        }
    }

    public IReadOnlyList<HfMessage> Messages(int limit = 500)
    {
        lock (_gate)
        {
            using var db = Open();
            return ReadAll<HfMessage>(db, "messages", limit).ToArray();
        }
    }

    public HfInboxUnread Js8Unread()
    {
        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT value, COUNT(*) OVER () FROM messages
                WHERE json_extract(value, '$.Unread') = 1 AND json_extract(value, '$.Incoming') = 1
                    AND json_extract(value, '$.Format') = $format
                ORDER BY json_extract(value, '$.Created') DESC, rowid DESC LIMIT 1
                """;
            query.Parameters.AddWithValue("$format", (int)HfMessageFormat.Js8Direct);
            using var reader = query.ExecuteReader();
            return reader.Read() ? new(reader.GetInt32(1), JsonSerializer.Deserialize<HfMessage>(reader.GetString(0))) : new();
        }
    }

    public void MarkJs8Read(HfMessage message)
    {
        if (!message.Unread || !message.Incoming || message.Format != HfMessageFormat.Js8Direct) return;
        lock (_gate)
        {
            using var db = Open();
            using var update = db.CreateCommand();
            update.CommandText = "UPDATE messages SET value=json_set(value, '$.Unread', json('false')) WHERE id=$id";
            update.Parameters.AddWithValue("$id", IncomingKey(message.Simulated, message.To, message.From, message.Id));
            update.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<HfMessage> Js8ChatMessages() =>
        Messages(-1, [HfMessageFormat.Js8Public, HfMessageFormat.Js8Direct, HfMessageFormat.Js8Relay, HfMessageFormat.Js8CqReply],
            filterLegacyReports: false, chatView: true);

    public IReadOnlyList<HfMessage> Js8InboxMessages() =>
        Messages(-1, [HfMessageFormat.Js8Direct, HfMessageFormat.Js8Relay], filterLegacyReports: true);

    public IReadOnlyList<HfMessage> Messages(int limit, IReadOnlyList<HfMessageFormat> formats) =>
        Messages(limit, formats, filterLegacyReports: false);

    private IReadOnlyList<HfMessage> Messages(int limit, IReadOnlyList<HfMessageFormat> formats, bool filterLegacyReports, bool chatView = false, string? local = null, string? peer = null)
    {
        if (formats.Count == 0) return [];
        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            var parameters = new string[formats.Count];
            for (int index = 0; index < formats.Count; index++)
            {
                parameters[index] = $"$format{index}";
                query.Parameters.AddWithValue(parameters[index], (int)formats[index]);
            }
            query.CommandText = $"SELECT value FROM messages WHERE COALESCE(json_extract(value, '$.Format'), $legacy) IN ({string.Join(", ", parameters)})";
            if (local is not null && peer is not null)
            {
                query.CommandText += """
                     AND ((json_extract(value, '$.From') = $local AND json_extract(value, '$.To') = $peer)
                       OR (json_extract(value, '$.From') = $peer AND json_extract(value, '$.To') = $local))
                    """;
                query.Parameters.AddWithValue("$local", local);
                query.Parameters.AddWithValue("$peer", peer);
            }
            if (chatView)
            {
                query.CommandText += " AND (json_extract(value, '$.Format') = $public OR json_extract(value, '$.Incoming') = 0)";
                query.Parameters.AddWithValue("$public", (int)HfMessageFormat.Js8Public);
            }
            // Older versions saved report bodies without their command. Match the original directed frame
            // before hiding a row so a real message containing only a number is still readable.
            if (filterLegacyReports)
            {
                query.CommandText += """
                     AND NOT (
                        json_extract(messages.value, '$.Incoming') = 1 AND EXISTS (
                            SELECT 1 FROM js8_band
                            WHERE time_ms = CAST(ROUND(unixepoch(json_extract(messages.value, '$.Created'), 'subsec') * 1000) AS INTEGER)
                            AND json_extract(js8_band.value, '$.Directed') = 1
                            AND rtrim(json_extract(js8_band.value, '$.Text'), ' ♢♦…') COLLATE NOCASE IN (
                                json_extract(messages.value, '$.From') || ': ' || json_extract(messages.value, '$.To')
                                    || ' HEARTBEAT SNR ' || json_extract(messages.value, '$.Text'),
                                json_extract(messages.value, '$.From') || ': ' || json_extract(messages.value, '$.To')
                                    || ' SNR ' || json_extract(messages.value, '$.Text')
                            )
                        )
                     )
                    """;
            }
            query.CommandText += " ORDER BY rowid DESC LIMIT $limit";
            query.Parameters.AddWithValue("$legacy", (int)HfMessageFormat.HfLink);
            query.Parameters.AddWithValue("$limit", limit);
            using var reader = query.ExecuteReader();
            var messages = new List<HfMessage>();
            while (reader.Read()) messages.Add(JsonSerializer.Deserialize<HfMessage>(reader.GetString(0))!);
            return messages;
        }
    }

    public IReadOnlyList<HfAudit> Audit()
    {
        lock (_gate)
        {
            using var db = Open();
            return ReadAll<HfAudit>(db, "audit", 200).ToArray();
        }
    }

    public void Cancel(Guid id) => ChangeRequest(id, retry: false);
    public void Retry(Guid id) => ChangeRequest(id, retry: true);

    public void DeleteMessage(HfMessage message)
    {
        lock (_gate)
        {
            if (_modem.CurrentCount == 0) throw new InvalidOperationException("Wait for the active modem operation to finish.");
            string key = message.Incoming ? IncomingKey(message.Simulated, message.To, message.From, message.Id) : message.Id.ToString("D");
            using var db = Open();
            using var transaction = db.BeginTransaction();
            if (Execute(db, "DELETE FROM messages WHERE id=$id", key, transaction: transaction) == 0)
                throw new InvalidOperationException("The message is no longer in the list.");
            if (message.Incoming)
                Execute(db, "INSERT OR IGNORE INTO deleted_incoming (id) VALUES ($id)", key, transaction: transaction);
            Record(db, Operator, message.Incoming ? "Received message deleted" : "Outgoing message deleted", message.Id, transaction);
            transaction.Commit();
        }
    }

    private void ChangeRequest(Guid id, bool retry)
    {
        lock (_gate)
        {
            using var db = Open();
            var message = GetMessage(db, id);
            if (message.Incoming) throw new InvalidOperationException("Select an outgoing transmission request.");
            if (retry)
            {
                if (message.Status is not (HfStatus.Failed or HfStatus.Unconfirmed))
                    throw new InvalidOperationException("Only failed or unconfirmed messages can be retried.");
                SetStatus(db, message, HfStatus.AwaitingApproval, "", Operator);
            }
            else
            {
                if (message.Status != HfStatus.AwaitingApproval) throw new InvalidOperationException("Only unsent requests can be cancelled.");
                SetStatus(db, message, HfStatus.Cancelled, "", Operator);
            }
        }
    }

    public async Task ProbeAsync(bool allowLive, CancellationToken stop)
    {
        EnterModem();
        try
        {
            var station = Station();
            CheckMode(station, allowLive);
            using var deadline = Deadline(station, stop);
            await _adapter(station, HfSimulation.NoAcknowledgement).ProbeAsync(station, deadline.Token);
        }
        finally { _modem.Release(); }
    }

    public async Task<HfStatus> ApproveAndSendAsync(Guid id, HfSimulation simulation, bool allowLive, CancellationToken stop)
    {
        EnterModem();
        try
        {
            HfStation station;
            HfMessage message;
            lock (_gate)
            {
                using var db = Open();
                station = LoadStation(db);
                CheckMode(station, allowLive);
                message = Read<HfMessage>(db, "messages", id.ToString("D")) ?? throw new InvalidOperationException("This message is no longer available to resend.");
                if (message.Incoming || message.Status != HfStatus.AwaitingApproval)
                    throw new InvalidOperationException("Select a message awaiting approval.");
                if (message.Simulated != station.Simulation || message.From != station.Callsign)
                    throw new InvalidOperationException("Station or simulation mode changed. Restore it or queue a new message.");
                if (message.Format == HfMessageFormat.MercuryBroadcast)
                    MercuryBroadcast.ValidateText(message.From, message.Text, station.BroadcastMode);
                message = message with { Attempt = Guid.NewGuid(), Sent = null };
                message = SetStatus(db, message, HfStatus.Sending, "", Operator, "Approved and transmission started");
            }
            bool oneWay = message.Format != HfMessageFormat.HfLink;
            string protocol = message.Format switch
            {
                HfMessageFormat.MercuryChat => HfPacket.MercuryChat,
                HfMessageFormat.MercuryBroadcast => MercuryBroadcast.Protocol,
                _ => HfPacket.Version
            };
            var packet = new HfPacket(protocol,
                "message", id, message.Attempt, message.From, message.To, message.Text);
            using var deadline = Deadline(station, stop);
            bool handedToModem = false;
            HfStatus status;
            string detail;
            try
            {
                var response = await _adapter(station, simulation).SendAsync(station, packet, () =>
                {
                    handedToModem = true;
                    lock (_gate)
                    {
                        using var db = Open();
                        message = SetStatus(db, message with { Sent = DateTimeOffset.UtcNow },
                            oneWay ? HfStatus.Sending : HfStatus.Sent, "Written to local modem.", Operator);
                    }
                }, deadline.Token);
                bool delivered = response?.Confirms(packet) == true && handedToModem;
                if (oneWay && handedToModem)
                {
                    status = HfStatus.Sent;
                    detail = message.Format == HfMessageFormat.MercuryBroadcast
                        ? "Broadcast submitted to the local modem. Broadcast has no delivery receipt."
                        : "Mercury Chat transfer finished. Ask the other station to reply to confirm receipt.";
                }
                else
                {
                    status = delivered ? HfStatus.Delivered : HfStatus.Unconfirmed;
                    detail = delivered ? "Matching HFLink receipt received from the destination station." : "No matching destination receipt.";
                }
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException or System.Net.Sockets.SocketException or InvalidDataException)
            {
                status = handedToModem ? HfStatus.Unconfirmed : HfStatus.Failed;
                detail = error is TimeoutException or OperationCanceledException
                    ? (stop.IsCancellationRequested ? "Modem operation stopped." : "Mercury session timed out.") : error.Message;
            }
            lock (_gate)
            {
                using var db = Open();
                if (status == HfStatus.Delivered) message = message with { Delivered = DateTimeOffset.UtcNow };
                SetStatus(db, message, status, detail, Operator);
            }
            return status;
        }
        finally { _modem.Release(); }
    }

    public async Task ReceiveAsync(bool allowLive,
        Func<HfMessage, CancellationToken, Task<bool>> approveReceipt, CancellationToken stop,
        Action<HfMessage>? onReceived = null, bool broadcast = false)
    {
        EnterModem();
        try
        {
            HfStation station;
            lock (_gate)
            {
                using var db = Open();
                station = LoadStation(db);
                CheckMode(station, allowLive);
                Record(db, Operator, broadcast ? "Broadcast receive window opened" : "Attended receive window opened");
            }
            using var deadline = Deadline(station, stop);
            var approved = new HashSet<Guid>();
            try { await _adapter(station, HfSimulation.NoAcknowledgement).ReceiveAsync(station, AcceptPacketAsync, deadline.Token, broadcast); }
            catch (OperationCanceledException) when (broadcast && deadline.IsCancellationRequested && !stop.IsCancellationRequested) { }

            async Task<HfPacket?> AcceptPacketAsync(HfPacket packet, CancellationToken token)
            {
                if (packet.Type != "message") return null;
                HfMessageFormat format;
                if (broadcast)
                {
                    if (packet.Protocol != MercuryBroadcast.Protocol || packet.To != MercuryBroadcast.Destination || packet.From == station.Callsign) return null;
                    format = HfMessageFormat.MercuryBroadcast;
                }
                else
                {
                    if (packet.Protocol is not (HfPacket.Version or HfPacket.MercuryChat) || packet.To != station.Callsign) return null;
                    format = packet.Protocol == HfPacket.MercuryChat ? HfMessageFormat.MercuryChat : HfMessageFormat.HfLink;
                    if (format == HfMessageFormat.MercuryChat) HfPacket.ValidateChatText(packet.Text);
                    else HfPacket.ValidateText(packet.Text);
                }
                HfMessage message;
                bool isNew;
                string key = IncomingKey(station.Simulation, packet.To, packet.From, packet.Id);
                lock (_gate)
                {
                    using var db = Open();
                    using var deleted = db.CreateCommand();
                    deleted.CommandText = "SELECT 1 FROM deleted_incoming WHERE id=$id";
                    deleted.Parameters.AddWithValue("$id", key);
                    if (deleted.ExecuteScalar() is not null) return null;
                    var existing = Read<HfMessage>(db, "messages", key);
                    if (existing is not null && (existing.Text != packet.Text || existing.Attempt == packet.Attempt)) return null;
                    isNew = existing is null;
                    var now = DateTimeOffset.UtcNow;
                    message = existing is null
                        ? new(packet.Id, packet.From, packet.To, packet.Text!, "", "", now, now, true, station.Simulation, HfStatus.Received,
                            Attempt: packet.Attempt, Format: format)
                        : existing with { Attempt = packet.Attempt };
                    using var transaction = db.BeginTransaction();
                    Write(db, "messages", key, message, transaction);
                    RememberStation(db, new(packet.From, now, format, station.Simulation), transaction);
                    if (isNew) Record(db, packet.From, "Incoming message stored", packet.Id, transaction);
                    transaction.Commit();
                }
                if (isNew) onReceived?.Invoke(message);
                if (format != HfMessageFormat.HfLink || !approved.Add(packet.Attempt) || !await approveReceipt(message, token)) return null;
                token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    using var db = Open();
                    Record(db, Operator, "Receipt transmission authorized", packet.Id);
                }
                return packet.Acknowledge();
            }
        }
        finally { _modem.Release(); }
    }

    private static CancellationTokenSource Deadline(HfStation station, CancellationToken stop)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(stop);
        source.CancelAfter(TimeSpan.FromSeconds(station.TimeoutSeconds));
        return source;
    }

    private static void CheckMode(HfStation station, bool allowLive)
    {
        HfStation.Call(station.Callsign);
        if (!station.Simulation && !allowLive) throw new InvalidOperationException("Live radio access is unavailable in this window.");
    }

    private void EnterModem()
    {
        if (!_modem.Wait(0)) throw new InvalidOperationException("A modem operation is already in progress.");
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    private HfStation LoadStation(SqliteConnection db) => WithStationMode(Read<HfStation>(db, "settings", "station") ?? new());
    private HfStation WithStationMode(HfStation station) => _stationSimulation is { } simulation && simulation != station.Simulation
        ? station with { Simulation = simulation } : station;
    internal static string IncomingKey(bool simulation, string to, string from, Guid id) => $"in:{simulation}:{to}:{from}:{id:D}";
    private static HfMessage GetMessage(SqliteConnection db, Guid id) =>
        Read<HfMessage>(db, "messages", id.ToString("D")) ?? throw new ArgumentException("Outgoing message not found.");

    private static HfMessage SetStatus(SqliteConnection db, HfMessage message, HfStatus status, string detail, string actor, string? audit = null)
    {
        message = message with { Status = status, Updated = DateTimeOffset.UtcNow, Detail = detail };
        SaveMessage(db, message, actor, audit ?? status.ToString());
        return message;
    }

    private static void SaveMessage(SqliteConnection db, HfMessage message, string actor, string audit)
    {
        using var transaction = db.BeginTransaction();
        Write(db, "messages", message.Id.ToString("D"), message, transaction);
        Record(db, actor, audit, message.Id, transaction);
        transaction.Commit();
    }

    private static void Record(SqliteConnection db, string actor, string audit, Guid? message = null, SqliteTransaction? transaction = null) =>
        Execute(db, "INSERT INTO audit(value) VALUES($value)", value: JsonSerializer.Serialize(new HfAudit(DateTimeOffset.UtcNow, actor, audit, message)), transaction: transaction);

    private static void Write<T>(SqliteConnection db, string table, string id, T value, SqliteTransaction? transaction = null) =>
        Execute(db, $"INSERT INTO {table}(id,value) VALUES($id,$value) ON CONFLICT(id) DO UPDATE SET value=excluded.value",
            id, JsonSerializer.Serialize(value), transaction);

    private static T? Read<T>(SqliteConnection db, string table, string id, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT value FROM {table} WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json) : default;
    }

    private static IEnumerable<T> ReadAll<T>(SqliteConnection db, string table, int limit = -1)
    {
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT value FROM {table} ORDER BY rowid DESC LIMIT $limit";
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        while (reader.Read()) yield return JsonSerializer.Deserialize<T>(reader.GetString(0))!;
    }

    private static int Execute(SqliteConnection db, string sql, string? id = null, string? value = null, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        if (id is not null) command.Parameters.AddWithValue("$id", id);
        if (value is not null) command.Parameters.AddWithValue("$value", value);
        return command.ExecuteNonQuery();
    }
}
