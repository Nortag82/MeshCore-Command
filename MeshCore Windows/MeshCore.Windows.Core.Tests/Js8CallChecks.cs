using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MeshCore.Windows.Core;

internal static class Js8CallChecks
{
    public static async Task RunAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var stop = timeout.Token;
        using var client = new Js8CallClient();
        await client.ConnectAsync(((IPEndPoint)listener.LocalEndpoint).Port, stop);
        using var peer = await listener.AcceptTcpClientAsync(stop);
        using var input = new StreamReader(peer.GetStream(), leaveOpen: true);
        using var output = new StreamWriter(peer.GetStream(), leaveOpen: true) { NewLine = "\n", AutoFlush = true };
        await client.RequestAsync("STATION.GET_CALLSIGN", "", stop);
        await client.RequestAsync("RX.GET_CALL_ACTIVITY", "", stop);
        using (var station = JsonDocument.Parse((await input.ReadLineAsync(stop))!))
        using (var contacts = JsonDocument.Parse((await input.ReadLineAsync(stop))!))
            Check(station.RootElement.GetProperty("type").GetString() == "STATION.GET_CALLSIGN" &&
                station.RootElement.GetProperty("params").GetProperty("_ID").GetInt64() !=
                contacts.RootElement.GetProperty("params").GetProperty("_ID").GetInt64(),
                "Concurrent JS8Call requests use different IDs");
        await output.WriteLineAsync("""{"type":"STATION.CALLSIGN","value":"M0ABC","params":{"_ID":1}}""");
        Check(await client.ReadAsync(stop) is { Type: "STATION.CALLSIGN", Value: "M0ABC" }, "JS8Call station reply");
        await client.RequestAsync("RIG.SET_FREQ", "", stop, dialHz: 7_078_000);
        using (var dial = JsonDocument.Parse((await input.ReadLineAsync(stop))!))
            Check(dial.RootElement.GetProperty("params").GetProperty("DIAL").GetInt32() == 7_078_000, "CAT dial change sends hertz");
        long queueProbe = client.ReserveRequestId();
        await client.RequestAsync("TX.GET_QUEUE_DEPTH", "", stop, requestId: queueProbe);
        using (var query = JsonDocument.Parse((await input.ReadLineAsync(stop))!))
            Check(query.RootElement.GetProperty("type").GetString() == "TX.GET_QUEUE_DEPTH" &&
                query.RootElement.GetProperty("params").GetProperty("_ID").GetInt64() == queueProbe, "Scheduled broadcast queue probe is correlated");
        await output.WriteLineAsync($"{{\"type\":\"TX.QUEUE_DEPTH\",\"value\":\"\",\"params\":{{\"_ID\":{queueProbe},\"DEPTH\":0}}}}");
        var queueReply = await client.ReadAsync(stop);
        Check(queueReply.Type == "TX.QUEUE_DEPTH" && queueReply.Params.GetProperty("_ID").GetInt64() == queueProbe &&
            Js8CallClient.Number(queueReply.Params, "DEPTH") == 0, "Modem reports an idle transmit queue");
        Check(Maidenhead.Center(" io91 ") == (51.5, -1) && Maidenhead.Center("ZZ99") is null,
            "Maidenhead map pins use the centre of a valid grid");

        string direct = Js8CallClient.Compose("g1xyz", "Hello from HFLink", false);
        Check(direct == "G1XYZ MSG HELLO FROM HFLINK", "Direct uses the stock JS8 inbox command");
        Check(Js8CallClient.Compose("@allcall", "Hello", true) == "@ALLCALL  HELLO", "Standard public group");
        Check(Js8CallClient.ComposeHeartbeat("g1xyz", "io91ab") == "G1XYZ: HEARTBEAT IO91",
            "Heartbeat uses the standard command, callsign and four-character locator");
        Check(Js8CallClient.IsHeartbeatAnnouncement("@HB", "HEARTBEAT IO91") &&
            !Js8CallClient.IsHeartbeatAnnouncement("M0ABC", "HEARTBEAT SNR -12") &&
            !Js8CallClient.IsHeartbeatAnnouncement("@ALLCALL", "CQ CQ CQ IO91"), "Only complete heartbeat announcements trigger retries");
        Check(Js8CallClient.Compose("G1XYZ", "Hello", false, "G2XYZ") == "G2XYZ MSG TO:G1XYZ HELLO" &&
            Js8CallClient.RelayQuery("G2XYZ") == "G2XYZ QUERY MSGS" &&
            Js8CallClient.RelayQuery("G2XYZ", 12) == "G2XYZ QUERY MSG 12", "Stock relay storage and retrieval commands");
        await client.RequestAsync("TX.SEND_MESSAGE", direct, stop);
        using (var data = JsonDocument.Parse((await input.ReadLineAsync(stop))!))
            Check(data.RootElement.GetProperty("value").GetString() == direct, "JS8Call receives the approved plain-text command");
        await output.WriteLineAsync("""{"type":"RX.DIRECTED","value":"M0ABC MSG HELLO BACK ♢","params":{"CMD":" MSG ","FROM":"G1XYZ","TO":"M0ABC","SNR":-12,"UTC":1769740328005,"TEXT":"M0ABC MSG HELLO BACK ♢"}}""");
        var evt = await client.ReadAsync(stop);
        var incoming = Js8CallClient.DecodeReceived(evt.Params, evt.Value)!;
        Check(incoming is { From: "G1XYZ", To: "M0ABC", Text: "HELLO BACK", Snr: -12 }, "Stock directed reception decodes");

        using var publicFrame = JsonDocument.Parse("""{"FROM":"G1XYZ","TO":"@ALLCALL","CMD":" ","TEXT":"@ALLCALL  HELLO EVERYONE ♢"}""");
        Check(Js8CallClient.DecodeReceived(publicFrame.RootElement, "") is { Text: "HELLO EVERYONE", Command: "" },
            "JS8Call public message strips the addressed group");
        using var relayFrame = JsonDocument.Parse("""{"FROM":"G2XYZ","TO":"M0ABC","CMD":" YES","TEXT":"M0ABC YES MSG ID 12 +1 ♢"}""");
        Check(Js8CallClient.DecodeReceived(relayFrame.RootElement, "") is { Text: "MSG ID 12 +1", Command: "YES" },
            "Stock relay response exposes its message ID");

        try
        {
            _ = new Js8LinkSettings(BroadcastSchedule: new("HELLO", 0)).Validate();
            throw new InvalidOperationException("An invalid repeat interval was accepted.");
        }
        catch (ArgumentException) { }
        var directory = Directory.CreateTempSubdirectory("mcc-js8-check-");
        string database = Path.Combine(directory.FullName, "hflink-native.sqlite3");
        try
        {
            var link = new HfLink(database);
            Check(link.Js8Settings().BroadcastSchedule is null && link.Js8CommandContacts().Count == 0, "Existing profiles default to standard JS8 with repeating off");
            const string endpoint = "{0.0.0.00000000}.{01234567-89AB-CDEF-0123-456789ABCDEF}";
            var catStation = new Js8StationSettings("M0ABC", "IO91", endpoint, endpoint, "RTS", "COM5", .2m, 0, 1500, false,
                CatPort: "COM13", CatBaud: 38400, CatRadio: Js8CatRadio.Hamlib, HamlibModel: 1027);
            Check(!catStation.DisableCatFlowControl, "Hamlib flow control defaults to the existing model configuration");
            link.SaveJs8Settings(new Js8LinkSettings(PublicGroup: "@GROUP/1", Relay: "G2XYZ", BroadcastSchedule: new(" on air ", 15), HeartbeatMinutes: 30,
                ShowWaterfall: false, HideHeartbeats: true, Station: catStation with { DisableCatFlowControl = true }));
            link.SetJs8CommandContact("g1xyz", enabled: true);
            link.SetJs8CommandContact("g2xyz", enabled: true);
            link.SetJs8CommandContact("G2XYZ", enabled: false);
            link.HearJs8Stations([new(incoming.From, incoming.Time, HfMessageFormat.Js8Direct, false, "IO91")]);
            link.HearJs8Stations([new(incoming.From, incoming.Time.AddMinutes(1), HfMessageFormat.Js8Direct, false)]);
            link.SaveJs8Drafts(new("G1XYZ", "DRAFT DIRECT", "DRAFT PUBLIC"));
            var band = new Js8BandDecode(incoming.Time, 14_078_000, 1590, -12, "G1XYZ: G2XYZ HEARD");
            Check(link.SaveJs8BandDecode(band) && !link.SaveJs8BandDecode(band), "Band decodes deduplicate");
            Check(link.SaveJs8BandDecode(band with { Bits = 1, Speed = 1 }) &&
                link.LoadJs8BandActivity(1).Single().Bits == 1, "A live frame upgrades an earlier polling snapshot");
            var emissions = new[]
            {
                band with { Text = "G1XYZ: G2XYZ HEL", Bits = 1, Speed = 1 },
                band with { Time = band.Time.AddSeconds(5), Text = "OTHER STATION", Offset = 1660, Bits = 3, Speed = 1 },
                band with { Time = band.Time.AddSeconds(10), Text = "LO ", Offset = 1591, Bits = 0, Speed = 1 },
                band with { Time = band.Time.AddSeconds(20), Text = "WORLD", Offset = 1589, Bits = 2, Speed = 1 },
                band with { Time = band.Time.AddSeconds(30), Text = "NEW TRANSMISSION", Bits = 3, Speed = 1 }
            };
            var assembled = Js8BandTransmissions.Assemble(emissions.Reverse());
            Check(assembled.Select(row => row.Text).SequenceEqual(["NEW TRANSMISSION", "G1XYZ: G2XYZ HELLO WORLD", "OTHER STATION"]),
                "JS8 bursts retain split words and stay separate by signal and first/last flags");
            Check(Js8BandTransmissions.Assemble([emissions[0], emissions[3]]).Single().Text.Contains(" … WORLD"),
                "Missing bursts remain visible as a gap");
            Check(Js8BandTransmissions.Assemble(emissions.Append(band with { Directed = true, Text = "G1XYZ: G2XYZ HELLO WORLD ♢" }))
                .Select(row => row.Text).SequenceEqual(["NEW TRANSMISSION", "G1XYZ: G2XYZ HELLO WORLD ♢", "OTHER STATION"]),
                "Completed directed text replaces the matching grouped raw transmission");
            Check(link.RecordJs8Received(incoming, HfMessageFormat.Js8Direct) is not null &&
                link.RecordJs8Received(incoming, HfMessageFormat.Js8Direct) is null, "Repeat receives and inbox refreshes deduplicate");
            await link.SubmitJs8Async("M0ABC", "G1XYZ", "HELLO", HfMessageFormat.Js8Direct, () => Task.CompletedTask);
            var reopened = new HfLink(database);
            Check(reopened.Js8Settings().Station is { DisableCatFlowControl: true, CatPort: "COM13", Ptt: "RTS", SerialPort: "COM5" },
                "CAT flow control persists across restarts independently of the PTT port");
            Check(reopened.Messages(1, [HfMessageFormat.Js8Direct]).Single().Status == HfStatus.Submitted &&
                reopened.Messages(-1, [HfMessageFormat.Js8Public]).Count == 0,
                "HFLink message tabs filter by format and preserve newest-first ordering");
            Check(reopened.Js8CommandContacts().SetEquals(["G1XYZ"]) &&
                reopened.Js8Settings().BroadcastSchedule == new Js8BroadcastSchedule("ON AIR", 15) &&
                reopened.Js8Settings().HeartbeatMinutes == 30 &&
                !reopened.Js8Settings().ShowWaterfall && reopened.Js8Settings().HideHeartbeats,
                "Command contact flags and repeat settings persist");
            Check(reopened.Js8Settings().Relay == "G2XYZ" && reopened.HeardStations(false).Single() is { Callsign: "G1XYZ", Grid: "IO91" } &&
                reopened.LoadJs8BandActivity(250).Single() == (band with { Bits = 1, Speed = 1 }) && reopened.LoadJs8Drafts().Broadcast == "DRAFT PUBLIC" &&
                reopened.Messages().Any(message => message is { Status: HfStatus.Submitted, Delivered: null }),
                "JS8 history, contact grids, settings and drafts persist and submission never claims delivery");

            var outgoing = reopened.Js8InboxMessages().First(message => !message.Incoming);
            int resent = 0;
            await reopened.SubmitJs8Async(outgoing.From, outgoing.To, outgoing.Text, outgoing.Format,
                () => { resent++; return Task.CompletedTask; }, dialHz: 7_078_000, resend: outgoing.Id);
            outgoing = reopened.Js8InboxMessages().Single(message => !message.Incoming);
            Check(resent == 1 && outgoing.CanResendJs8 && outgoing.Js8DialHz == 7_078_000,
                "Resending transmits once and updates the original row");
            var ack = new Js8Received("G1XYZ", "M0ABC", "", "ACK", outgoing.Updated.AddSeconds(30), null);
            Check(reopened.AcknowledgeJs8(ack with { From = "G2XYZ" }, 7_078_000) is null &&
                reopened.AcknowledgeJs8(ack with { To = "M0DEF" }, 7_078_000) is null &&
                reopened.AcknowledgeJs8(ack with { Time = outgoing.Updated.AddMinutes(16) }, 7_078_000) is null &&
                reopened.AcknowledgeJs8(ack, 14_078_000) is null,
                "Unrelated, stale and other-band acknowledgements leave the row pending");
            Check(reopened.AcknowledgeJs8(ack, 7_078_000) is { Status: HfStatus.Delivered } confirmed &&
                confirmed.Id == outgoing.Id && confirmed.Delivered == ack.Time && !confirmed.CanResendJs8 &&
                reopened.AcknowledgeJs8(ack, 7_078_000) is null,
                "Matching ACK persists delivery, removes Resend, and ignores a duplicate");
            await reopened.SubmitJs8Async("M0ABC", "G3XYZ", "FIRST", HfMessageFormat.Js8Direct, () => Task.CompletedTask);
            await reopened.SubmitJs8Async("M0ABC", "G3XYZ", "SECOND", HfMessageFormat.Js8Direct, () => Task.CompletedTask);
            Check(reopened.AcknowledgeJs8(ack with { From = "G3XYZ" }, null) is null,
                "A bare ACK cannot distinguish two outstanding messages to the same station");

            const string firstId = "1234ABCD0001", secondId = "1234ABCD0002";
            Check(HfCommandDelivery.Parse(new("G1XYZ", "M0ABC", $"HFLC1 MSG {firstId} DELIVER ME", "MSG", ack.Time, null))
                == ("MSG", firstId, "DELIVER ME"), "Command delivery parses the readable wire format");
            await reopened.SubmitJs8Async("M0ABC", "G1XYZ", "ONE", HfMessageFormat.Js8Direct, () => Task.CompletedTask,
                dialHz: 7_078_000, deliveryId: firstId);
            await reopened.SubmitJs8Async("M0ABC", "G1XYZ", "TWO", HfMessageFormat.Js8Direct, () => Task.CompletedTask,
                dialHz: 7_078_000, deliveryId: secondId);
            var receipt = ack with { Time = DateTimeOffset.UtcNow.AddSeconds(5), Command = "MSG", Text = $"HFLC1 RECEIVED {secondId}" };
            const int retryDial = 7_078_000;
            await reopened.SubmitJs8Async("M0ABC", "G4XYZ", "RETRY ME", HfMessageFormat.Js8Direct,
                () => Task.CompletedTask, dialHz: retryDial);
            var toRetry = reopened.Js8InboxMessages().Single(message => message.Text == "RETRY ME");
            Check(reopened.Js8HeartbeatRetryCandidate("M0ABC", "G4XYZ", retryDial, DateTimeOffset.UtcNow) is null,
                "Heartbeat retry waits for the original ACK");
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                db.Open();
                using var age = db.CreateCommand();
                age.CommandText = "UPDATE messages SET value=json_set(value, '$.Updated', $retryTime) WHERE id=$id";
                age.Parameters.AddWithValue("$retryTime", DateTimeOffset.UtcNow.AddMinutes(-3).ToString("O"));
                age.Parameters.AddWithValue("$id", toRetry.Id.ToString("D"));
                age.ExecuteNonQuery();
            }
            var retryNow = DateTimeOffset.UtcNow;
            Check(reopened.Js8HeartbeatRetryCandidate("M0ABC", "G4XYZ", retryDial, retryNow)?.Id == toRetry.Id &&
                reopened.Js8HeartbeatRetryCandidate("M0ABC", "G4XYZ", 14_078_000, retryNow) is null &&
                reopened.Js8HeartbeatRetryCandidate("M0ABC", "G5XYZ", retryDial, retryNow) is null,
                "Heartbeat retry matches the recipient and transmit dial");
            int retries = 0;
            await reopened.SubmitJs8Async(toRetry.From, toRetry.To, toRetry.Text, toRetry.Format,
                () => { retries++; return Task.CompletedTask; }, dialHz: retryDial, resend: toRetry.Id, heartbeatRetry: true);

            var restarted = new HfLink(database);
            Check(retries == 1 && restarted.Js8InboxMessages().Single(message => message.Text == "RETRY ME") is
                { Status: HfStatus.Submitted, Js8HeartbeatRetried: true } retry && retry.Id == toRetry.Id &&
                restarted.Js8HeartbeatRetryCandidate("M0ABC", "G4XYZ", retryDial, retry.Updated.AddMinutes(3)) is null &&
                restarted.AcknowledgeJs8(new("G4XYZ", "M0ABC", "", "ACK", retry.Updated.AddSeconds(1), null), retryDial)?.Id == retry.Id,
                "Automatic retry reuses the row, retains its limit on restart, and matches the next ACK");
            Check(restarted.AcknowledgeJs8(ack, 7_078_000) is null &&
                restarted.AcknowledgeJs8Delivery(receipt with { From = "G2XYZ" }, 7_078_000, secondId) is null &&
                restarted.AcknowledgeJs8Delivery(receipt, 14_078_000, secondId) is null &&
                restarted.AcknowledgeJs8Delivery(receipt, 7_078_000, secondId) is { Text: "TWO", Status: HfStatus.Delivered } &&
                restarted.Js8InboxMessages().Single(message => message.Js8DeliveryId == firstId).Status == HfStatus.Submitted,
                "Delivery receipts survive restart and identify only one message from the correct station and band");
            var deliveredMessage = new Js8Received("G1XYZ", "M0ABC", "DELIVER ME", "MSG", receipt.Time, null);
            Check(restarted.RecordJs8Received(deliveredMessage, HfMessageFormat.Js8Direct, unread: true, deliveryId: firstId) is not null &&
                restarted.RecordJs8Received(deliveredMessage with { Time = receipt.Time.AddMinutes(1) },
                    HfMessageFormat.Js8Direct, unread: true, deliveryId: firstId) is null &&
                restarted.HasJs8Delivery(deliveredMessage, firstId) &&
                !restarted.HasJs8Delivery(deliveredMessage with { Text = "CHANGED" }, firstId),
                "Retransmission supports repeating the receipt without creating a second Inbox entry");
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(directory.FullName)) File.Delete(file);
            directory.Delete();
        }
        Console.WriteLine("JS8Call TCP, standard message commands and HFLink storage checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
