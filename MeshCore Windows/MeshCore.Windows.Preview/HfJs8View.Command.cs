using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View
{
    private readonly record struct CommandLink(string Peer, int Dial, int Speed);
    private readonly record struct CommandProbe(string Id, DateTimeOffset Expires);
    private readonly Dictionary<CommandLink, CommandProbe> _commandProbes = [];
    private readonly Dictionary<CommandLink, DateTimeOffset> _commandPeers = [], _commandInboundPeers = [];
    private readonly Button _checkCommandLink, _sendConfirmed;

    private bool CommandLinkReady(string call) => _settings.Station is { } station && _commandContacts.Contains(call) &&
        _commandPeers.TryGetValue(new(call, station.DialHz, station.Speed), out var deadline) && deadline > DateTimeOffset.UtcNow;

    private async Task CheckCommandLinkAsync()
    {
        if (!CanSendNative || _settings.Station is not { } current ||
            !Js8CallClient.TryCall(_destination.Text, out string peer) || !_commandContacts.Contains(peer) || peer == _callsign)
            return;
        var link = new CommandLink(peer, current.DialHz, current.Speed);
        var now = DateTimeOffset.UtcNow;
        if (_commandProbes.TryGetValue(link, out var pending) && pending.Expires > now)
        {
            SetStatus($"Waiting for {peer} to confirm Command support. Standard JS8 is available.");
            return;
        }
        var probe = new CommandProbe(HfCommandDelivery.NewId(), now.AddMinutes(6));
        string command = HfCommandDelivery.Compose(peer, "CHECK", probe.Id);
        if (!ConfirmTransmission(command) || !CanSendNative || _settings.Station != current) return;
        var (station, executable) = PrepareNativeTransmit();
        _commandProbes[link] = probe;
        try
        {
            await SendNativeAsync(command, station, executable);
            if (!_txHalted) SetStatus($"Command link check sent to {peer}. Waiting for confirmation.");
        }
        catch
        {
            _commandProbes.Remove(link);
            throw;
        }
    }

    private bool HandleCommandDelivery(Js8Received received, int dial, int offset)
    {
        if (received.To != _callsign || received.From == _callsign ||
            _settings.Station is not { } station || HfCommandDelivery.Parse(received) is not { } packet)
            return false;

        if (packet.Kind == "RECEIVED")
        {
            if (_store.AcknowledgeJs8Delivery(received, dial, packet.Id) is not null)
            {
                MarkRowsDirty(_inbox);
                SetStatus($"Sent and Received · Command receipt from {received.From}");
                return true;
            }
            return _commandContacts.Contains(received.From);
        }
        if (!_commandContacts.Contains(received.From)) return false;
        var link = new CommandLink(received.From, dial, station.Speed);
        var now = DateTimeOffset.UtcNow;
        switch (packet.Kind)
        {
            case "CHECK" when station.AutoReply && !_txHalted:
                if (QueueNativeReply(HfCommandDelivery.Compose(received.From, "READY", packet.Id), station, offset))
                    _commandInboundPeers[link] = now.AddMinutes(30);
                break;
            case "READY" when _commandProbes.TryGetValue(link, out var probe) &&
                probe.Expires > now && probe.Id == packet.Id:
                _commandProbes.Remove(link);
                _commandPeers[link] = now.AddMinutes(20);
                SetStatus($"Command link verified with {received.From}.");
                SetActions();
                break;
            case "MSG" when _commandInboundPeers.TryGetValue(link, out var expires) && expires > now:
                var message = received with { Text = packet.Text };
                bool saved = StoreReceived(message, notify: true, deliveryId: packet.Id) ||
                    _store.HasJs8Delivery(message, packet.Id);
                if (saved && station.AutoReply)
                    QueueNativeReply(HfCommandDelivery.Compose(received.From, "RECEIVED", packet.Id), station, offset);
                break;
        }
        return true;
    }

    private void ClearCommandLinks()
    {
        _commandProbes.Clear();
        _commandPeers.Clear();
        _commandInboundPeers.Clear();
    }
}
