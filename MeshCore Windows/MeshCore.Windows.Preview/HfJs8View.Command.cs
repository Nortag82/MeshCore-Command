using System.ComponentModel;
using System.Text.Json;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View
{
    private const int NormalCommandSpeed = 0, FastCommandSpeed = 1;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool FastCommandListening { get; set; }

    private readonly record struct CommandLink(string Peer, int Dial, int Speed);
    private readonly record struct CommandProbe(string Id, DateTimeOffset Expires);
    private readonly Dictionary<CommandLink, CommandProbe> _commandProbes = [];
    private readonly Dictionary<CommandLink, DateTimeOffset> _commandPeers = [], _commandInboundPeers = [];
    private readonly Button _checkCommandLink, _sendConfirmed;

    private bool CanReceiveCommandSpeed(Js8StationSettings station, int speed) =>
        speed == station.Speed || speed == FastCommandSpeed && station.Speed == NormalCommandSpeed &&
        station.AutoCommandSpeed && FastCommandListening;

    private bool CommandPeerReady(CommandLink link) =>
        _commandPeers.TryGetValue(link, out var deadline) && deadline > DateTimeOffset.UtcNow;

    private bool CommandLinkReady(string call) => _settings.Station is { } station && _commandContacts.Contains(call) &&
        CommandPeerReady(new(call, station.DialHz, station.Speed)) &&
        !(station.Speed == NormalCommandSpeed && FastCommandListening &&
          _commandProbes.TryGetValue(new(call, station.DialHz, FastCommandSpeed), out var probe) &&
          probe.Expires > DateTimeOffset.UtcNow);

    private int CommandTransmitSpeed(Js8StationSettings station, string peer) =>
        station.Speed == NormalCommandSpeed && CanReceiveCommandSpeed(station, FastCommandSpeed) &&
        CommandPeerReady(new(peer, station.DialHz, FastCommandSpeed)) ? FastCommandSpeed : station.Speed;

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
        var probe = new CommandProbe(HfCommandParts.ProbeId(), now.AddMinutes(6));
        string command = HfCommandDelivery.Compose(peer, "CHECK", probe.Id);
        if (!ConfirmTransmission(command, note: current.AutoCommandSpeed && current.Speed == NormalCommandSpeed
            ? "HFLink may also transmit one Fast probe after the Normal link is verified." : null) ||
            !CanSendNative || _settings.Station != current) return;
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

    internal bool HandleCommandDelivery(Js8Received received, int dial, int offset, int? receivedSpeed = null)
    {
        if (received.To != _callsign || received.From == _callsign ||
            _settings.Station is not { } station) return false;
        if (HfCommandParts.Parse(received) is { } part)
            return HandleCommandPart(received, dial, offset, receivedSpeed ?? station.Speed, station, part);
        if (HfCommandDelivery.Parse(received) is not { } packet) return false;

        int speed = receivedSpeed ?? station.Speed;
        if (!CanReceiveCommandSpeed(station, speed)) return true;

        if (packet.Kind == "RECEIVED")
        {
            if (_store.AcknowledgeJs8Delivery(received, dial, packet.Id, receiptSpeed: speed) is not null)
            {
                if (_partQuery is { } query && query.Peer == received.From && query.Dial == dial && query.Id == packet.Id)
                    query.Reply.TrySetResult(-1);
                MarkRowsDirty(_inbox, _contacts);
                SetStatus($"Sent and Received · Command receipt from {received.From}");
                return true;
            }
            return _commandContacts.Contains(received.From);
        }
        if (!_commandContacts.Contains(received.From)) return false;
        var link = new CommandLink(received.From, dial, speed);
        var normalLink = new CommandLink(received.From, dial, NormalCommandSpeed);
        bool secondaryFast = speed != station.Speed;
        var now = DateTimeOffset.UtcNow;
        switch (packet.Kind)
        {
            case "CHECK" when station.AutoReply && !_txHalted &&
                (!secondaryFast || _commandInboundPeers.TryGetValue(normalLink, out var normalExpires) && normalExpires > now):
                bool partsRequested = HfCommandParts.Requested(packet.Id);
                string reply = partsRequested ? HfCommandParts.Confirm(packet.Id) : packet.Id;
                if (QueueNativeReply(HfCommandDelivery.Compose(received.From, "READY", reply), station with { Speed = speed }, offset))
                {
                    _commandInboundPeers[link] = now.AddMinutes(30);
                    if (partsRequested) _partsInbound[link] = now.AddMinutes(30);
                }
                break;
            case "READY" when _commandProbes.TryGetValue(link, out var probe) &&
                probe.Expires > now && (probe.Id == packet.Id ||
                    HfCommandParts.Requested(probe.Id) && HfCommandParts.Confirm(probe.Id) == packet.Id):
                _commandProbes.Remove(link);
                _commandPeers[link] = now.AddMinutes(20);
                if (probe.Id != packet.Id) _partsPeers[link] = now.AddMinutes(20);
                else _partsPeers.Remove(link);
                SetStatus($"Command link verified with {received.From} in {HfJs8SettingsDialog.SpeedName(speed)}.");
                SetActions();
                if (speed == NormalCommandSpeed && CanReceiveCommandSpeed(station, FastCommandSpeed) && FastCommandListening)
                    _ = ProbeFastCommandLinkAsync(station, received.From, offset);
                break;
            case "MSG" when _commandInboundPeers.TryGetValue(link, out var expires) && expires > now:
                var message = received with { Text = packet.Text };
                bool saved = StoreReceived(message, notify: true, deliveryId: packet.Id) ||
                    _store.HasJs8Delivery(message, packet.Id);
                if (saved && station.AutoReply)
                    QueueNativeReply(HfCommandDelivery.Compose(received.From, "RECEIVED", packet.Id), station with { Speed = speed }, offset);
                break;
        }
        return true;
    }

    private async Task ProbeFastCommandLinkAsync(Js8StationSettings current, string peer, int offset)
    {
        var link = new CommandLink(peer, current.DialHz, FastCommandSpeed);
        if (!CanSendNative || _settingsDialogOpen || CommandPeerReady(link) || _commandProbes.ContainsKey(link) ||
            _nativeRxStop is not { } receiver) return;

        string id = HfCommandParts.ProbeId();
        var probe = new CommandProbe(id, DateTimeOffset.UtcNow.AddMinutes(3));
        _commandProbes[link] = probe;
        SetActions();
        try
        {
            var (_, executable) = PrepareNativeTransmit();
            var fast = current with { Speed = FastCommandSpeed, Offset = offset is >= 100 and <= 3500 ? offset : current.Offset };
            await SendNativeAsync(HfCommandDelivery.Compose(peer, "CHECK", id), fast, executable);
            if (_commandProbes.TryGetValue(link, out var pending) && pending == probe)
            {
                SetStatus($"Waiting for {peer} to confirm Fast. Normal is available if the probe times out.");
                await Task.Delay(TimeSpan.FromSeconds(90), receiver.Token);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or
            ArgumentException or TimeoutException or UnauthorizedAccessException or Win32Exception or
            System.Runtime.InteropServices.COMException or JsonException)
        {
            // The established Normal link remains available if the Fast attempt fails.
        }
        finally
        {
            if (_commandProbes.TryGetValue(link, out var pending) && pending == probe)
            {
                _commandProbes.Remove(link);
                if (!IsDisposed && !_txHalted && CommandPeerReady(new(peer, current.DialHz, NormalCommandSpeed)))
                {
                    SetStatus($"Fast link unconfirmed with {peer}. Using Normal.");
                    SetActions();
                }
            }
        }
    }

    private void ClearCommandLinks()
    {
        _commandProbes.Clear();
        _commandPeers.Clear();
        _commandInboundPeers.Clear();
        _partsPeers.Clear();
        _partsInbound.Clear();
    }
}
