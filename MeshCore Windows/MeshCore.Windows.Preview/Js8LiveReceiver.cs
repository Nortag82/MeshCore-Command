using System.Diagnostics;
using System.Threading.Channels;
using MeshCore.Windows.Core;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

namespace MeshCore.Windows.Preview;

internal sealed record Js8LiveResult(DateTimeOffset Start, Js8PhyFrame[] Frames, int Mode = 0);

internal static class Js8LiveReceiver
{
    private sealed class DecodeLane(int mode)
    {
        internal int Mode { get; } = mode;
        internal Js8ReceiveSlots Slots { get; } = new(mode);
        internal Channel<Js8ReceiveSlot> Pending { get; } = Channel.CreateBounded<Js8ReceiveSlot>(new BoundedChannelOptions(2)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    internal static int[] ReceiveModes(Js8StationSettings station) => station.MultiDecode
        ? [station.Speed, .. new[] { 0, 4, 1, 2, 8 }.Where(mode => mode != station.Speed)]
        : station.AutoCommandSpeed && station.Speed == 0 ? [0, 1] : [station.Speed];

    internal static async Task RunAsync(string executable, string endpoint, int mode, int offset,
        IProgress<string> status, IProgress<double> level, IProgress<Js8LiveResult> decoded, CancellationToken stop, bool useClean = false,
        HfReceiveChannel selection = HfReceiveChannel.Mix, IReadOnlyList<int>? receiveModes = null)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(endpoint);
        if (device.DataFlow != DataFlow.Capture || device.State != DeviceState.Active)
            throw new InvalidOperationException("The selected radio input is unavailable.");
        using var capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 50);
        var format = capture.WaveFormat;
        if (format is WaveFormatExtensible extensible) format = extensible.ToStandardWaveFormat();
        if (format.Channels < 1 || format.SampleRate < 8000 ||
            format.Encoding is not (WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat) ||
            format.BitsPerSample is not (8 or 16 or 24 or 32) ||
            format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample != 32)
            throw new InvalidOperationException("The selected input uses an unsupported audio format.");
        HfWaterfallSpectrum.CheckChannel(format, selection);
        var resampler = new WdlResampler();
        resampler.SetMode(true, 2, false);
        resampler.SetFilterParms();
        resampler.SetFeedMode(true);
        resampler.SetRates(format.SampleRate, Js8ReceiveSlots.SampleRate);
        var lanes = (receiveModes ?? [mode]).Select(speed => new DecodeLane(speed)).ToArray();
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(stop);
        float[] output = [];
        short[] pcm = [];
        long lastLevel = Stopwatch.GetTimestamp();
        float windowPeak = 0;
        capture.DataAvailable += (_, audio) =>
        {
            if (stopped.IsCancellationRequested) return;
            var observed = DateTimeOffset.UtcNow;
            int frames = audio.BytesRecorded / format.BlockAlign;
            if (frames == 0) return;
            var start = observed.AddSeconds(-frames / (double)format.SampleRate - resampler.GetCurrentLatency());
            int inputCount = resampler.ResamplePrepare(frames, 1, out var input, out int inputOffset);
            for (int index = 0; index < inputCount; index++)
            {
                float sample = HfWaterfallSpectrum.ReadMonoFrame(audio.Buffer.AsSpan(index * format.BlockAlign), format, selection);
                input[inputOffset + index] = sample;
                windowPeak = Math.Max(windowPeak, Math.Abs(sample));
            }
            if (Stopwatch.GetElapsedTime(lastLevel) >= TimeSpan.FromMilliseconds(200))
            {
                level.Report(20 * Math.Log10(Math.Max(windowPeak, 0.00001f)));
                windowPeak = 0;
                lastLevel = Stopwatch.GetTimestamp();
            }
            int capacity = (int)Math.Ceiling(frames * (double)Js8ReceiveSlots.SampleRate / format.SampleRate) + 128;
            if (output.Length < capacity) { output = new float[capacity]; pcm = new short[capacity]; }
            int count = resampler.ResampleOut(output, 0, inputCount, capacity, 1);
            for (int index = 0; index < count; index++)
                pcm[index] = (short)Math.Round(Math.Clamp(output[index], -1, 1) * short.MaxValue);
            foreach (var lane in lanes)
                lane.Slots.Add(pcm.AsSpan(0, count), start, slot => lane.Pending.Writer.TryWrite(slot));
        };
        capture.RecordingStopped += (_, result) =>
        {
            foreach (var lane in lanes) lane.Pending.Writer.TryComplete(result.Exception ??
                (stopped.IsCancellationRequested ? null : new IOException("The radio audio input stopped.")));
        };
        capture.StartRecording();
        status.Report(lanes.Length == 1
            ? $"Receiving from {device.FriendlyName} · waiting for a complete {lanes[0].Slots.PeriodSeconds} s UTC slot"
            : $"Receiving from {device.FriendlyName} · {lanes.Length} JS8 speeds");
        var readers = lanes.Select(DecodeAsync).ToArray();
        try { await await Task.WhenAny(readers).ConfigureAwait(false); }
        finally
        {
            await stopped.CancelAsync().ConfigureAwait(false);
            capture.StopRecording();
            try { await Task.WhenAll(readers).ConfigureAwait(false); }
            catch (Exception) when (readers.Any(reader => reader.IsFaulted) || stopped.IsCancellationRequested) { }
        }

        async Task DecodeAsync(DecodeLane lane)
        {
            var token = stopped.Token;
            await using var decoder = new Js8ReceiveDecoder(executable, message =>
                status.Report(lanes.Length == 1 ? message : $"{HfJs8SettingsDialog.SpeedName(lane.Mode)} · {message}"), useClean);
            await foreach (var slot in lane.Pending.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                var frames = await decoder.DecodeAsync(slot, lane.Mode, offset, token).ConfigureAwait(false);
                decoded.Report(new(slot.Start, frames, lane.Mode));
            }
        }
    }
}
