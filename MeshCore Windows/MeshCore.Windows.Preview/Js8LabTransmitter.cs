using System.IO.Ports;
using MeshCore.Windows.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MeshCore.Windows.Preview;

internal enum Js8TransmitPhase { Waiting, OnAir, CatReceive }

internal sealed class Js8PttLease(Action<bool> setLine, Action closePort)
{
    private readonly object _gate = new();
    private bool _asserted;
    private bool _released;
    internal bool ReleasedSuccessfully { get; private set; }
    internal HfCatReleaseException? UnconfirmedReceive { get; private set; }

    internal void Assert(CancellationToken stop)
    {
        lock (_gate)
        {
            stop.ThrowIfCancellationRequested();
            if (_released) throw new OperationCanceledException(stop);
            _asserted = true;
            setLine(true);
        }
    }

    internal void Release()
    {
        lock (_gate)
        {
            _released = true;
            if (!_asserted) return;
            try { setLine(false); ReleasedSuccessfully = true; }
            catch (HfCatReleaseException error) { UnconfirmedReceive = error; }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                closePort();
            }
            _asserted = false;
        }
    }
}

internal static class Js8LabTransmitter
{
    // The bundled gfsk8 worker writes unit-amplitude tones at a peak of 12,000 in PCM16.
    // Use the same full-scale reference for the attenuation slider as JS8Call.
    internal static IWaveProvider TransmitAudio(WaveStream wave, int attenuationDb)
    {
        return new VolumeSampleProvider(wave.ToSampleProvider())
        {
            Volume = (float)(short.MaxValue / 12000d * Math.Pow(10, -attenuationDb / 20d))
        }.ToWaveProvider16();
    }

    internal static bool SupportsPtt(Js8StationSettings? station) => station?.Ptt is "VOX" or "RTS" or "DTR" ||
        station is { Ptt: "CAT", CatRadio: Js8CatRadio.IcomIc7610 or Js8CatRadio.Hamlib };

    internal static async Task PlayAsync(Js8StationSettings station, string wav, int mode, int frames,
        Action<string> report, CancellationToken stop, Action<Js8TransmitPhase>? phase = null)
    {
        if (!SupportsPtt(station)) throw new InvalidOperationException("Choose VOX, RTS, DTR or a supported radio with CAT PTT in HFLink Settings.");
        int periodSeconds = new Js8ReceiveSlots(mode).PeriodSeconds;
        using var wave = new WaveFileReader(wav);
        if (frames is < 1 or > 8 || wave.WaveFormat is not { Encoding: WaveFormatEncoding.Pcm, BitsPerSample: 16, Channels: 1, SampleRate: 12_000 } ||
            wave.Length != (long)frames * periodSeconds * 12_000 * sizeof(short))
            throw new InvalidDataException("The modem returned an invalid transmit WAV.");
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(station.Output);
        if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render)
            throw new InvalidOperationException("Reconnect the selected transmit audio device.");
        using var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 50);
        output.Init(TransmitAudio(wave, station.TxAudioAttenuationDb));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error) finished.TrySetException(error);
            else finished.TrySetResult();
        };
        using var icom = station.CatRadio == Js8CatRadio.IcomIc7610 ? new IcomIc7610(station) : null;
        using var hamlib = station.CatRadio == Js8CatRadio.Hamlib ? await Task.Run(() => new HamlibRig(station), stop) : null;
        if (icom is not null) await Task.Run(() => icom.CheckTransmitDial(station.DialHz), stop);
        if (hamlib is not null) await Task.Run(() => hamlib.CheckTransmitDial(station.DialHz), stop);
        using var port = station.Ptt is "RTS" or "DTR" ? new SerialPort(station.SerialPort)
        {
            Handshake = Handshake.None, RtsEnable = false, DtrEnable = false
        } : null;
        port?.Open();
        TimeSpan lead = TimeSpan.FromSeconds((double)station.TxDelay);
        long eligible = DateTimeOffset.UtcNow.Add(lead).AddMilliseconds(250).ToUnixTimeMilliseconds();
        long period = periodSeconds * 1000L;
        var start = DateTimeOffset.FromUnixTimeMilliseconds((eligible / period + 1) * period);
        phase?.Invoke(Js8TransmitPhase.Waiting);
        report($"Waiting for the {start:HH:mm:ss} UTC slot · {frames} frame(s).");
        await WaitUntilAsync(start - lead, stop);
        using var cutoff = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cutoff.CancelAfter(lead + wave.TotalTime + TimeSpan.FromSeconds(1));
        Action<bool> key = asserted => SetPtt(port, station.Ptt, asserted);
        if (station.Ptt == "CAT") key = hamlib is not null ? hamlib.SetPtt : icom!.SetPtt;
        var ptt = new Js8PttLease(key, () => port?.Close());
        using var release = cutoff.Token.UnsafeRegister(_ =>
        {
            try { ptt.Release(); }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
        }, null);
        try
        {
            await Task.Run(() => ptt.Assert(cutoff.Token), cutoff.Token);
            await WaitUntilAsync(start, cutoff.Token);
            cutoff.Token.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow - start > TimeSpan.FromMilliseconds(400))
                throw new InvalidOperationException("Windows missed the transmit slot. Try sending again.");
            report($"Transmitting {frames} frame(s) · {periodSeconds} s slots.");
            output.Play();
            phase?.Invoke(Js8TransmitPhase.OnAir);
            await finished.Task.WaitAsync(cutoff.Token);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested && cutoff.IsCancellationRequested)
        {
            throw new TimeoutException("HF Lab reached its TX time limit. Verify the radio is back in RX.");
        }
        finally
        {
            try
            {
                await Task.Run(ptt.Release);
                if (ptt.UnconfirmedReceive is { } error) throw error;
                if (station.Ptt == "CAT" && ptt.ReleasedSuccessfully) phase?.Invoke(Js8TransmitPhase.CatReceive);
            }
            finally { output.Stop(); }
        }
    }

    private static async Task WaitUntilAsync(DateTimeOffset time, CancellationToken stop)
    {
        TimeSpan delay = time - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, stop);
    }

    private static void SetPtt(SerialPort? port, string method, bool asserted)
    {
        if (port is null) return;
        if (method == "RTS") port.RtsEnable = asserted;
        else port.DtrEnable = asserted;
    }
}
