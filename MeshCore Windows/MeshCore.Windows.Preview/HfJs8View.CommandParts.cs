using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View
{
    private sealed record PartQuery(string Peer, int Dial, int Speed, string Id, string Hash, int Count,
        DateTimeOffset Started, TaskCompletionSource<int> Reply);
    private readonly Dictionary<CommandLink, DateTimeOffset> _partsPeers = [], _partsInbound = [];
    private PartQuery? _partQuery;

    private bool PartsReady(Js8StationSettings station, string peer, int speed) =>
        _partsPeers.TryGetValue(new(peer, station.DialHz, speed), out var expires) && expires > DateTimeOffset.UtcNow;

    private bool HandleCommandPart(Js8Received received, int dial, int offset, int speed,
        Js8StationSettings station, HfCommandParts.Packet packet)
    {
        if (!_commandContacts.Contains(received.From)) return false;
        if (dial != station.DialHz || !CanReceiveCommandSpeed(station, speed)) return true;
        if (packet.Kind == "HAVE")
        {
            if (_partQuery is { } query && query.Peer == received.From && query.Dial == dial && query.Speed == speed &&
                query.Id == packet.Id && query.Hash == packet.Hash && query.Count == packet.Count && received.Time >= query.Started)
                query.Reply.TrySetResult(packet.Mask);
            return true;
        }
        if (!_partsInbound.TryGetValue(new(received.From, dial, speed), out var until) || until <= DateTimeOffset.UtcNow) return true;
        var transfer = _store.TrackJs8Parts(received, dial, packet);
        var replyStation = station with { Speed = speed };
        if (transfer?.Complete is { } text)
        {
            var message = received with { Text = text };
            if ((StoreReceived(message, notify: true, deliveryId: packet.Id) || _store.HasJs8Delivery(message, packet.Id)) && station.AutoReply)
                QueueNativeReply(HfCommandDelivery.Compose(received.From, "RECEIVED", packet.Id), replyStation, offset);
        }
        else if (packet.Kind == "ASK" && station.AutoReply)
        {
            string reply = HfCommandParts.Compose(received.From, packet with { Kind = "HAVE", Mask = transfer?.Mask ?? 0 });
            QueueNativeReply(reply, replyStation, offset);
        }
        return true;
    }

    private async Task<bool> SendCommandPartsAsync(string to, string body, string id, HfMessage? resend = null)
    {
        if (!CanSendNative || !CommandLinkReady(to) || _settings.Station is not { } configured) return false;
        int speed = resend is null ? CommandTransmitSpeed(configured, to) : configured.Speed;
        if (!PartsReady(configured, to, speed) && speed != configured.Speed) speed = configured.Speed;
        if (!PartsReady(configured, to, speed))
        {
            SetStatus("This station has not confirmed missing-piece retries. Recheck the Command link or use standard JS8.");
            return false;
        }
        if (resend is not null && resend.Js8DialHz != configured.DialHz)
        {
            SetStatus("Return to the original dial frequency before resending.");
            return false;
        }
        string note = resend is null ? "HFLink will send this in numbered pieces." : "HFLink will ask which pieces are missing and send those pieces.";
        if (!ConfirmTransmission($"{to}  {body}", resend is not null, $"{note} JS8 speed: {HfJs8SettingsDialog.SpeedName(speed)}") ||
            !CanSendNative || !CommandLinkReady(to) || _settings.Station != configured || !PartsReady(configured, to, speed) ||
            _nativeRxStop is not { } receiver) return false;

        var (_, executable) = PrepareNativeTransmit();
        var station = configured with { Speed = speed };
        string[] parts = HfCommandParts.Split(body);
        string hash = HfCommandParts.Checksum(body);
        var stop = receiver.Token;
        _sending = true;
        SetActions();
        try
        {
            await _store.SubmitJs8Async(_callsign, to, body, HfMessageFormat.Js8Direct, async () =>
            {
                int mask = 0;
                if (resend is not null)
                {
                    var reply = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _partQuery = new(to, station.DialHz, speed, id, hash, parts.Length, DateTimeOffset.UtcNow, reply);
                    try
                    {
                        await SendNativeAsync(HfCommandParts.Compose(to, new("ASK", id, hash, parts.Length)), station, executable);
                        SetOutgoingProgress("Waiting for missing-piece report");
                        SetStatus($"Waiting for {to} to report missing pieces.");
                        try { mask = await reply.Task.WaitAsync(TimeSpan.FromSeconds(9 * new Js8ReceiveSlots(speed).PeriodSeconds), stop); }
                        catch (TimeoutException error)
                        {
                            throw new InvalidOperationException("No missing-piece report arrived. The message remains available to resend.", error);
                        }
                        if (mask < 0) return;
                    }
                    finally { _partQuery = null; }
                }
                for (int index = 0; index < parts.Length; index++)
                {
                    stop.ThrowIfCancellationRequested();
                    if (_txHalted || !_commandContacts.Contains(to)) throw new OperationCanceledException(stop);
                    if ((mask & (1 << index)) != 0) continue;
                    _outgoingPiece = $"{(resend is null ? "Piece" : "Retrying piece")} {index + 1} of {parts.Length}";
                    SetOutgoingProgress("Preparing");
                    await SendNativeAsync(HfCommandParts.Compose(to, new("PART", id, hash, parts.Length, index, parts[index])),
                        station, executable);
                }
            }, dialHz: station.DialHz, resend: resend?.Id, deliveryId: id, fragmented: true, started: BeginOutgoing);
            if (!_txHalted) SetStatus("Command transfer finished. Check the Inbox for delivery status.");
            return true;
        }
        finally
        {
            _sending = false;
            if (!IsDisposed) { EndOutgoing(); MarkRowsDirty(_inbox, _contacts); SetActions(); }
        }
    }
}
