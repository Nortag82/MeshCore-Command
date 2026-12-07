using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed partial class HfJs8View
{
    private CancellationTokenSource? _nativeRxStop, _nativeTxStop;
    private bool _catRxUnconfirmed;
    private Task? _nativeRx, _nativeTx;
    private readonly List<NativeMessage> _nativeMessages = [];
    private readonly Queue<NativeAcknowledgement> _nativeAcknowledgements = new();
    private static readonly Regex GeneralCq = new(@"\ACQ(?:\s*CQ){0,2}(?:\s+[A-R]{2}[0-9]{2}(?:[A-X]{2})?)?\z");
    private readonly Dictionary<string, DateTimeOffset> _recentCqReplies = new(StringComparer.Ordinal);
    private DateTimeOffset _nextCqReply;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool ReplyToCq { get; set; }
    private sealed record HeartbeatRetry(HfMessage Message, int Speed, DateTimeOffset Due, DateTimeOffset Expires);
    private HeartbeatRetry? _heartbeatRetry;
    private readonly System.Windows.Forms.Timer _nativeAckTimer = new() { Interval = 250 };
    private sealed record NativeAcknowledgement(string Command, string To, int Dial, int Offset, int Speed, DateTimeOffset Expires, string? CqRecipient);
    internal int PendingNativeAcknowledgements => _nativeAcknowledgements.Count;
    private sealed class NativeMessage(int mode, int offset, DateTimeOffset slot, string header)
    {
        internal int Mode { get; } = mode;
        internal int Offset { get; } = offset;
        internal DateTimeOffset Slot { get; set; } = slot;
        internal StringBuilder Text { get; } = new(header);
    }

    private bool NativeReady => _nativeRx is { IsCompleted: false } && _callsign.Length > 0;
    private bool CanSendNative => NativeReady && !_txHalted && !_radioChecking && !_sending && _nativeTx is null &&
        _lab?.IsTransmitting != true && Js8LabTransmitter.SupportsPtt(_settings.Station);

    private bool HasAntennaTunerControl => _settings.Station is
        { CatRadio: Js8CatRadio.Hamlib, HamlibModel: HamlibRig.YaesuFt450Model };
    private bool CanTuneAntenna => HasAntennaTunerControl && CanSendNative && !_haltInProgress;

    private async Task TuneAntennaAsync()
    {
        if (!CanTuneAntenna) return;
        var (station, _) = PrepareNativeTransmit();
        if (MessageBox.Show(this,
                $"Start the FT-450 antenna tuner on {station.DialHz / 1_000_000m:0.000000} MHz? The radio will transmit a tuning carrier. Confirm the frequency is clear.",
                "Tune antenna", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;
        if (!CanTuneAntenna || _settings.Station != station) return;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_nativeRxStop!.Token);
        _nativeTxStop = stop;
        _activity.Text = "TX active";
        _catReceive.Visible = false;
        SetStatus("Running the FT-450 antenna tuner…");
        Task<bool> tuning = Task.Run(() =>
        {
            stop.Token.ThrowIfCancellationRequested();
            using var radio = new HamlibRig(station, tunerSession: true);
            return radio.TuneAntenna(stop.Token);
        }, stop.Token);
        _nativeTx = tuning;
        SetActions();
        try
        {
            bool sawCarrier = await tuning;
            SetStatus(sawCarrier ? "Antenna tuning ended. Radio confirmed RX. Check SWR."
                : "Tuner command sent. Radio reports RX. Check the TUNER indicator and SWR on the radio.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (HfCatReleaseException error) { HaltAfterUnconfirmedCatReceive(error); }
        finally
        {
            _nativeTx = null;
            _nativeTxStop = null;
            if (!IsDisposed)
            {
                _activity.Text = NativeReady && !_txHalted ? "RX" : "";
                SetActions();
            }
        }
    }

    private void StartNativeModem(bool dialAlreadyConfirmed = false)
    {
        if (!_connectAllowed || _txHalted || _nativeRx is { IsCompleted: false }) return;
        if (Js8PhyLab.CleanExecutable() is not { } executable)
        {
            SetStatus("The bundled gfsk8 modem is missing. Reinstall MeshCore Command.");
            return;
        }
        if (_settings.Station is not { } station)
        {
            SetStatus("Open Settings to configure your HF station.");
            return;
        }
        _nativeRxStop?.Dispose();
        _nativeRxStop = new CancellationTokenSource();
        _nativeMessages.Clear();
        _receiveStatistics.Reset(station.Speed, station.MultiDecode);
        _nativeRx = RunNativeReceiveAsync(executable, station, dialAlreadyConfirmed, _nativeRxStop.Token);
    }

    private async Task TuneNativeDialAsync(Js8StationSettings station, CancellationToken stop = default)
    {
        SetStatus("Setting the radio dial via CAT…");
        await Task.Run(() =>
        {
            if (station.CatRadio == Js8CatRadio.IcomIc7610)
            {
                using var radio = new IcomIc7610(station);
                radio.Tune(station.DialHz);
            }
            else
            {
                using var radio = new HamlibRig(station);
                radio.Tune(station.DialHz);
            }
        }, stop);
        stop.ThrowIfCancellationRequested();
        _catRxUnconfirmed = false;
        SetStatus($"CAT dial confirmed · {station.DialHz / 1_000_000m:0.000000} MHz");
    }

    private async Task RunNativeReceiveAsync(string executable, Js8StationSettings station, bool dialAlreadyConfirmed, CancellationToken stop)
    {
        int[] speeds = Js8LiveReceiver.ReceiveModes(station);
        var status = new Progress<string>(message =>
        {
            if (stop.IsCancellationRequested || IsDisposed) return;
            _callsign = station.Callsign;
            if (message.StartsWith("Receiving from ", StringComparison.Ordinal))
                FastCommandListening = speeds.Contains(FastCommandSpeed);
            if (!_txHalted && _nativeTx is null && _lab?.IsTransmitting != true)
            {
                _activity.Text = "RX";
                SetStatus(message);
            }
            SetActions();
        });
        var decoded = new Progress<Js8LiveResult>(batch =>
        {
            if (stop.IsCancellationRequested || IsDisposed || _nativeTx is not null || _lab?.IsTransmitting == true) return;
            try { ReceiveNative(batch, batch.Mode); }
            catch (Microsoft.Data.Sqlite.SqliteException error) { SetStatus(error.Message); }
        });
        var level = new Progress<double>(peak =>
        {
            if (stop.IsCancellationRequested || IsDisposed || _leaving) return;
            bool receiving = _nativeTx is null && _lab?.IsTransmitting != true;
            if (receiving) _recentAudio = (peak, Environment.TickCount64);
            if (_showWaterfall) ShowRxPeak(receiving ? peak : null);
        });
        try
        {
            if (!dialAlreadyConfirmed && station.CatRadio is Js8CatRadio.IcomIc7610 or Js8CatRadio.Hamlib)
                await TuneNativeDialAsync(station, stop);
            await Task.Run(() => Js8LiveReceiver.RunAsync(executable, station.Input, station.Speed, station.Offset,
                status, level, decoded, stop, useClean: true, selection: station.ReceiveChannel, receiveModes: speeds), stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or
            UnauthorizedAccessException or TimeoutException or Win32Exception or System.Runtime.InteropServices.COMException or JsonException)
        {
            SetStatus($"HFLink receive stopped. {error.Message}");
        }
        finally
        {
            FastCommandListening = false;
            _recentAudio = null;
            _callsign = "";
            ReplyToCq = false;
            _activity.Text = "";
            if (!IsDisposed) ShowRxPeak(null);
            ClearNativeAcknowledgements();
            ClearCommandLinks();
            StopSchedules();
            if (!IsDisposed && !Disposing && IsHandleCreated) BeginInvoke(() => SetActions());
        }
    }

    private async Task StopNativeModemAsync()
    {
        ReplyToCq = false;
        ClearNativeAcknowledgements();
        ClearCommandLinks();
        await CancelNativeTransmitAsync();
        if (_nativeRxStop is null) return;
        await _nativeRxStop.CancelAsync();
        if (_nativeRx is not null) await _nativeRx;
        _nativeRxStop.Dispose();
        _nativeRxStop = null;
        _nativeRx = null;
    }

    private async Task CancelNativeTransmitAsync()
    {
        _nativeTxStop?.Cancel();
        if (_nativeTx is not null)
        {
            try { await _nativeTx; }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or
                ArgumentException or TimeoutException or UnauthorizedAccessException or Win32Exception or
                System.Runtime.InteropServices.COMException or JsonException) { }
        }
    }

    private (Js8StationSettings Station, string Executable) PrepareNativeTransmit()
    {
        if (!NativeReady || _txHalted || _nativeTx is not null || _lab?.IsTransmitting == true ||
            _settings.Station is not { } station || Js8PhyLab.CleanExecutable() is not { } executable)
            throw new InvalidOperationException("The gfsk8 modem is busy or unavailable.");
        var external = System.Diagnostics.Process.GetProcessesByName("JS8Call");
        try
        {
            if (external.Length > 0)
                throw new InvalidOperationException("Transmission blocked. Close the separate JS8Call app, then try again.");
        }
        finally { foreach (var process in external) process.Dispose(); }
        return (station, executable);
    }

    private async Task SendNativeAsync(string command, Js8StationSettings station, string executable)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_nativeRxStop!.Token);
        _nativeTxStop = stop;
        _nativeTx = PlayNativeAsync(executable, station, command, stop.Token);
        SetActions();
        try { await _nativeTx; }
        finally
        {
            _nativeTx = null;
            _nativeTxStop = null;
            if (!IsDisposed)
            {
                _activity.Text = NativeReady && !_txHalted ? "RX" : "";
                SetActions();
            }
        }
    }

    private async Task PlayNativeAsync(string executable, Js8StationSettings station, string command, CancellationToken stop)
    {
        var directory = Directory.CreateTempSubdirectory("mcc-native-js8-");
        string wav = Path.Combine(directory.FullName, "tx.wav");
        try
        {
            int frames;
            await using (var modem = await Js8PhyClient.OpenAsync(executable, stop, useClean: true))
                frames = await modem.EncodeMessageAsync(wav, station.Speed, station.Offset, station.Callsign, station.Grid, command, stop);
            _activity.Text = "TX active";
            _catReceive.Visible = false;
            await Js8LabTransmitter.PlayAsync(station, wav, station.Speed, frames, SetStatus, stop, ReportTransmitPhase);
        }
        catch (HfCatReleaseException error)
        {
            HaltAfterUnconfirmedCatReceive(error);
            throw;
        }
        finally
        {
            File.Delete(wav);
            directory.Delete();
        }
    }

    private void HaltAfterUnconfirmedCatReceive(HfCatReleaseException error)
    {
        _catRxUnconfirmed = _txHalted = true;
        StopSchedules();
        ClearNativeAcknowledgements();
        SetStatus(error.Message);
    }

    internal void ReceiveNative(Js8LiveResult batch, int mode)
    {
        var period = TimeSpan.FromSeconds(new Js8ReceiveSlots(mode).PeriodSeconds);
        if (_settings.Station is not { } station) return;
        bool commandOnly = !station.MultiDecode && mode != station.Speed;
        _nativeMessages.RemoveAll(message => message.Mode == mode && batch.Start - message.Slot > period);
        int dial = station.DialHz;
        bool chatChanged = false;
        var frames = batch.Frames.Where(frame => !frame.LowConfidence).ToArray();
        if (!commandOnly) _receiveStatistics.Observe(batch.Start + period, frames);
        foreach (var frame in frames)
        {
            int offset = (int)Math.Round(frame.OffsetHz);
            if (!commandOnly && Js8CallClient.TryCall(frame.From, out string heard) && heard != _callsign)
            {
                var grid = Regex.Match(frame.Text, @"\bHEARTBEAT\s+([A-R]{2}\d{2})\b").Groups[1].Value;
                _snr[heard] = frame.Snr;
                _store.HearJs8Stations([new(heard, batch.Start, HfMessageFormat.Js8Direct, false, grid)]);
                MarkRowsDirty(_contacts);
            }
            if (frame.Text.Length == 0) continue;
            if (!commandOnly) chatChanged |= _store.SaveJs8BandDecode(new(batch.Start, dial, offset, frame.Snr, frame.Text, frame.Type, mode));
            if ((frame.Type & 1) != 0 && frame.From.Length != 0)
            {
                _nativeMessages.RemoveAll(message => message.Mode == mode && Math.Abs(message.Offset - offset) <= 8);
                _nativeMessages.Add(new(mode, offset, batch.Start, frame.Text));
            }
            else
            {
                var matches = _nativeMessages.Where(message => message.Mode == mode && batch.Start - message.Slot == period &&
                    Math.Abs(message.Offset - offset) <= 8).Take(2).ToArray();
                if (matches.Length != 1) continue;
                matches[0].Text.Append(frame.Text);
                matches[0].Slot = batch.Start;
            }
            if ((frame.Type & 2) == 0) continue;
            var completed = _nativeMessages.Where(message => message.Mode == mode && message.Slot == batch.Start &&
                Math.Abs(message.Offset - offset) <= 8).Take(2).ToArray();
            if (completed.Length != 1) continue;
            _nativeMessages.Remove(completed[0]);
            ReceiveNativeMessage(completed[0].Text.ToString(), batch.Start + period, dial, offset, frame.Snr, mode, commandOnly);
        }
        if (chatChanged) MarkRowsDirty(_chat);
    }

    private void ReceiveNativeMessage(string raw, DateTimeOffset time, int dial, int offset, int snr, int mode, bool commandOnly)
    {
        var match = Regex.Match(raw, @"^([A-Z0-9/]+):\s*([@A-Z0-9/]+)(?:\s(.*))?$");
        if (!match.Success) return;
        string from = match.Groups[1].Value, to = match.Groups[2].Value;
        string body = match.Groups[3].Value.Trim(), command = "";
        if (!commandOnly && to == "@ALLCALL" && GeneralCq.IsMatch(body)) TryReplyToCq(from, offset, snr, mode);
        if (body == "ACK") { command = "ACK"; body = ""; }
        else if (body.StartsWith("MSG ", StringComparison.Ordinal))
        {
            command = "MSG";
            body = body[4..];
            int separator = body.LastIndexOf(' ');
            if (separator < 1 || !ValidNativeChecksum(body[..separator], body[(separator + 1)..])) return;
            body = body[..separator];
        }
        else if (Js8CallClient.IsHeartbeatAnnouncement(to, body))
        {
            if (!commandOnly) QueueHeartbeatRetry(from, dial);
            return;
        }
        else if (body.StartsWith("HEARTBEAT", StringComparison.Ordinal)) return;
        else if (body.StartsWith("YES ", StringComparison.Ordinal)) { command = "YES"; body = body[4..]; }
        else if (body == "NO") { command = "NO"; body = ""; }
        if (commandOnly)
        {
            HandleCommandDelivery(new(from, to, body, command, time, snr, mode), dial, offset, mode);
            return;
        }
        string envelope = string.Join(" ", new[] { to, command, body }.Where(value => value.Length > 0));
        var fields = JsonSerializer.SerializeToElement(new { FROM = from, TO = to, CMD = command, TEXT = envelope,
            UTC = time.ToUnixTimeMilliseconds(), DIAL = dial, OFFSET = offset, SNR = snr, SPEED = mode });
        HandleApiMessage(new("RX.DIRECTED", $"{from}: {envelope} ♢", fields), acknowledgeNative: true);
    }

    private void TryReplyToCq(string from, int offset, int snr, int mode)
    {
        var now = DateTimeOffset.UtcNow;
        if (!ReplyToCq || _settings.Station is not { } station || now < _nextCqReply ||
            _nativeAcknowledgements.Count > 0 || offset is < 100 or > 3500 ||
            !Js8CallClient.TryCall(from, out string call) || call == station.Callsign)
            return;

        foreach (var old in _recentCqReplies.Where(entry => entry.Value <= now).ToArray())
            _recentCqReplies.Remove(old.Key);
        if (_recentCqReplies.ContainsKey(call)) return;

        if (!QueueNativeReply(Js8CallClient.ComposeCqReply(call, snr, station), station with { Speed = mode }, offset, cqRecipient: call)) return;
        _nextCqReply = now.AddMinutes(1);
        _recentCqReplies[call] = now.AddMinutes(10);
        SetStatus($"CQ reply queued for {call}.");
    }

    private void QueueNativeAcknowledgement(string from, Js8StationSettings station, int offset)
    {
        if (QueueNativeReply($"{from} ACK", station, offset))
            SetStatus($"Message received from {from}. ACK queued.");
    }

    private bool QueueNativeReply(string command, Js8StationSettings station, int offset, string? cqRecipient = null)
    {
        if (_txHalted || _nativeAcknowledgements.Count >= 8) return false;
        var expires = DateTimeOffset.UtcNow.AddSeconds(2 * new Js8ReceiveSlots(station.Speed).PeriodSeconds);
        _nativeAcknowledgements.Enqueue(new(command, station.Callsign, station.DialHz, offset, station.Speed, expires, cqRecipient));
        if (_connectAllowed) _nativeAckTimer.Start();
        return true;
    }

    private void QueueHeartbeatRetry(string from, int dial)
    {
        if (!_connectAllowed || !_settings.RetryOnHeartbeat || _settingsDialogOpen || _txHalted || _heartbeatRetry is not null ||
            _settings.Station is not { } station || dial != station.DialHz ||
            !Js8CallClient.TryCall(from, out string peer) || peer == station.Callsign) return;

        var now = DateTimeOffset.UtcNow;
        if (_store.Js8HeartbeatRetryCandidate(station.Callsign, peer, dial, now) is not { } message) return;
        int period = new Js8ReceiveSlots(station.Speed).PeriodSeconds;
        _heartbeatRetry = new(message, station.Speed, now.AddSeconds(period), now.AddSeconds(3 * period));
        _nativeAckTimer.Start();
    }

    private async Task TrySendHeartbeatRetryAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_heartbeatRetry is not { } pending || !_settings.RetryOnHeartbeat || _settingsDialogOpen ||
            pending.Expires <= now || _settings.Station is not { } station ||
            pending.Message.Js8DialHz != station.DialHz || pending.Speed != station.Speed || pending.Message.From != station.Callsign)
        {
            _heartbeatRetry = null;
            _nativeAckTimer.Stop();
            return;
        }
        if (pending.Due > now || !CanSendNative) return;

        _heartbeatRetry = null;
        _nativeAckTimer.Stop();
        var message = pending.Message;
        try
        {
            if (_store.Js8HeartbeatRetryCandidate(station.Callsign, message.To, station.DialHz, now)?.Id != message.Id) return;
            string command = Js8CallClient.Compose(message.To, message.Text, publicMessage: false);
            await SubmitNativeMessageAsync(command, message.To, message.Text, message.Format, resend: message.Id, heartbeatRetry: true);
            if (!_txHalted) SetStatus($"Retried message to {message.To} after hearing their heartbeat.");
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or
            ArgumentException or TimeoutException or UnauthorizedAccessException or Win32Exception or
            System.Runtime.InteropServices.COMException or JsonException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!_txHalted) SetStatus(error.Message);
        }
    }

    private void ClearNativeAcknowledgements()
    {
        _nativeAcknowledgements.Clear();
        _heartbeatRetry = null;
        if (!IsDisposed) _nativeAckTimer.Stop();
    }

    private async Task SendPendingNativeAcknowledgementAsync()
    {
        while (_nativeAcknowledgements.TryPeek(out var pending) &&
            (pending.Expires <= DateTimeOffset.UtcNow ||
             _settings.Station is not { } station ||
             (pending.CqRecipient is not null ? !ReplyToCq : !station.AutoReply) ||
             pending.Dial != station.DialHz || !(station.MultiDecode || CanReceiveCommandSpeed(station, pending.Speed)) || pending.To != station.Callsign))
            _nativeAcknowledgements.Dequeue();
        if (!_nativeAcknowledgements.TryPeek(out var acknowledgement))
        {
            await TrySendHeartbeatRetryAsync();
            return;
        }
        if (!CanSendNative) return;

        _nativeAcknowledgements.Dequeue();
        if (_nativeAcknowledgements.Count == 0 && _heartbeatRetry is null) _nativeAckTimer.Stop();
        await SendNativeAutomaticAsync(acknowledgement.Command, acknowledgement.Offset, acknowledgement.CqRecipient, acknowledgement.Speed);
    }

    private async Task SendNativeAutomaticAsync(string command, int? replyOffset = null, string? cqRecipient = null, int? replySpeed = null)
    {
        try
        {
            if (cqRecipient is not null)
            {
                string body = command[cqRecipient.Length..].TrimStart();
                await SubmitNativeMessageAsync(command, cqRecipient, body, HfMessageFormat.Js8CqReply, txOffset: replyOffset, commandSpeed: replySpeed);
            }
            else
            {
                var (station, executable) = PrepareNativeTransmit();
                if (replySpeed is { } speed) station = station with { Speed = speed };
                if (replyOffset is >= 100 and <= 3500) station = station with { Offset = replyOffset.Value };
                await SendNativeAsync(command, station, executable);
            }

            if (replyOffset.HasValue && !_txHalted) SetStatus("Automatic reply transmitted. Receiving.");
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or
            ArgumentException or TimeoutException or UnauthorizedAccessException or Win32Exception or
            System.Runtime.InteropServices.COMException or JsonException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!_txHalted) SetStatus(error.Message);
        }
    }

    internal static bool ValidNativeChecksum(string body, string checksum)
    {
        const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ+-./?";
        int crc = 0;
        foreach (byte value in Encoding.UTF8.GetBytes(body))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x8408 : crc >> 1;
        }
        return checksum.Length == 3 && checksum[0] == alphabet[crc / 1681] &&
            checksum[1] == alphabet[crc / 41 % 41] && checksum[2] == alphabet[crc % 41];
    }
}
