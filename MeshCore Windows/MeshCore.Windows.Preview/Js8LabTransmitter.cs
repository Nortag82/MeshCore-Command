using System.IO.Ports;
using MeshCore.Windows.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MeshCore.Windows.Preview;

internal static class Js8LabTransmitter
{
    internal static bool SupportsPtt(Js8StationSettings? station) => station?.Ptt is "VOX" or "RTS" or "DTR";

    internal static async Task PlayAsync(Js8StationSettings station, string wav, int mode, int frames,
        Action<string> report, CancellationToken stop)
    {
        if (!SupportsPtt(station)) throw new InvalidOperationException("HF Lab TX supports VOX, RTS and DTR PTT.");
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
        var attenuated = new VolumeSampleProvider(wave.ToSampleProvider())
        {
            Volume = (float)Math.Pow(10, -station.TxAudioAttenuationDb / 20d)
        };
        output.Init(attenuated.ToWaveProvider16());
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error) finished.TrySetException(error);
            else finished.TrySetResult();
        };
        using var port = station.Ptt == "VOX" ? null : new SerialPort(station.SerialPort)
        {
            Handshake = Handshake.None, RtsEnable = false, DtrEnable = false
        };
        port?.Open();
        TimeSpan lead = TimeSpan.FromSeconds((double)station.TxDelay);
        long eligible = DateTimeOffset.UtcNow.Add(lead).AddMilliseconds(250).ToUnixTimeMilliseconds();
        long period = periodSeconds * 1000L;
        var start = DateTimeOffset.FromUnixTimeMilliseconds((eligible / period + 1) * period);
        report($"Waiting for the {start:HH:mm:ss} UTC slot · {frames} frame(s).");
        await WaitUntilAsync(start - lead, stop);
        stop.ThrowIfCancellationRequested();
        try
        {
            SetPtt(port, station.Ptt, asserted: true);
            await WaitUntilAsync(start, stop);
            stop.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow - start > TimeSpan.FromMilliseconds(400))
                throw new InvalidOperationException("Windows missed the transmit slot. Try sending again.");
            report($"Transmitting {frames} frame(s) · {periodSeconds} s slots.");
            output.Play();
            await finished.Task.WaitAsync(wave.TotalTime + TimeSpan.FromSeconds(3), stop);
        }
        finally
        {
            try { output.Stop(); }
            finally { SetPtt(port, station.Ptt, asserted: false); }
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
