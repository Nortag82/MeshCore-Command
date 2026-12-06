using MeshCore.Windows.Core;
using System.Diagnostics;

internal static class Js8PhyChecks
{
    internal static async Task RunAsync()
    {
        var slots = new Js8ReceiveSlots(0);
        var utc = DateTimeOffset.UnixEpoch.AddMinutes(12);
        var complete = new List<Js8ReceiveSlot>();
        slots.Add(new short[12_000], utc.AddSeconds(-1), complete.Add);
        slots.Add(new short[60_000], utc, complete.Add);
        slots.Add(new short[120_000], utc.AddSeconds(5).AddMilliseconds(40), complete.Add);
        if (complete.Single().Start != utc || complete[0].Samples.Length != 180_000)
            throw new InvalidDataException("JS8 slots did not align to UTC across a jittered audio callback.");
        slots.Add(new short[60_000], utc.AddSeconds(15), complete.Add);
        slots.Add(new short[108_000], utc.AddSeconds(21), complete.Add);
        if (complete.Count != 1)
            throw new InvalidDataException("An interrupted JS8 slot must be discarded.");

        string? executable = Environment.GetEnvironmentVariable("MCC_JS8_PHY");
        if (string.IsNullOrWhiteSpace(executable)) return;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var worker = await Js8PhyClient.OpenAsync(executable, stop.Token);
        var directory = Directory.CreateTempSubdirectory("mcc-js8-phy-check-");
        try
        {
            foreach (int mode in new[] { 0, 4, 1, 2, 8 })
            {
                string wav = Path.Combine(directory.FullName, $"mode-{mode}.wav");
                const string frame = "01ABab23CDcd";
                await worker.EncodeWavAsync(wav, mode, 1500, frame, 3, stop.Token);
                var received = await worker.DecodeWavAsync(wav, mode, 1500, stop.Token);
                if (!received.Any(item => item.Frame == frame && item.Type == 3 && Math.Abs(item.OffsetHz - 1500) < 5))
                    throw new InvalidDataException($"JS8 mode {mode} did not recover its generated frame.");
            }
            if (Environment.GetEnvironmentVariable("MCC_JS8_UPSTREAM_FIXTURE") is { Length: > 0 } fixture)
            {
                var received = await worker.DecodeWavAsync(fixture, 0, 1500, stop.Token);
                if (!received.Any(frame => frame.Heartbeat && frame.Text.Length > 0 && frame.Text != frame.Frame))
                    throw new InvalidDataException("The upstream Normal sample did not produce a readable legacy heartbeat.");
                Console.WriteLine($"Offline upstream sample recovered {received.Length} JS8 frame(s).");
            }
            Console.WriteLine("The native JS8 PHY round-tripped all five modes through PCM WAV without radio hardware.");
            const string expected = "01ABab23CDcd";
            short[] samples;
            using (var reader = new BinaryReader(File.OpenRead(Path.Combine(directory.FullName, "mode-0.wav"))))
            {
                reader.BaseStream.Position = 44;
                samples = new short[(reader.BaseStream.Length - 44) / sizeof(short)];
                for (int index = 0; index < samples.Length; index++) samples[index] = reader.ReadInt16();
            }
            complete.Clear();
            slots.Add(samples.AsSpan(0, 72_000), utc.AddMinutes(1), complete.Add);
            slots.Add(samples.AsSpan(72_000), utc.AddMinutes(1).AddSeconds(6), complete.Add);
            await using var receiving = new Js8ReceiveDecoder(executable, Console.WriteLine);
            var first = await receiving.DecodeAsync(complete.Single(), 0, 1500, stop.Token);
            if (!first.Any(frame => frame.Frame == expected)) throw new InvalidDataException("Live receive path failed to decode its test slot.");
            using var failed = Process.GetProcessById(receiving.WorkerProcessId!.Value);
            failed.Kill();
            await failed.WaitForExitAsync(stop.Token);
            var recovered = await receiving.DecodeAsync(complete.Single(), 0, 1500, stop.Token);
            if (receiving.WorkerProcessId == failed.Id || !recovered.Any(frame => frame.Frame == expected))
                throw new InvalidDataException("The live receive decoder failed to recover after the worker exited.");
            Console.WriteLine("The receive path decoded a UTC-aligned slot and recovered after forced worker exit.");
            if (Environment.GetEnvironmentVariable("MCC_GFSK8_PHY") is { Length: > 0 } clean)
                await CheckCleanAsync(clean, worker, directory.FullName, stop.Token);
        }
        finally
        {
            foreach (string wav in Directory.EnumerateFiles(directory.FullName)) File.Delete(wav);
            directory.Delete();
        }
    }

    private static async Task CheckCleanAsync(string executable, Js8PhyClient stock, string directory, CancellationToken stop)
    {
        await using var clean = await Js8PhyClient.OpenAsync(executable, stop, useClean: true);
        foreach (int mode in new[] { 0, 4, 1, 2, 8 })
        {
            string reference = Path.Combine(directory, $"mode-{mode}.wav");
            var decoded = await clean.DecodeWavAsync(reference, mode, 1500, stop);
            if (!decoded.Any(frame => frame.Frame == "01ABab23CDcd" && frame.Type == 3))
                throw new InvalidDataException($"gfsk8-modem-clean did not decode the stock JS8 frame in mode {mode}.");

            string message = Path.Combine(directory, $"clean-{mode}.wav");
            int count = await clean.EncodeMessageAsync(message, mode, 1500, "M0ABC", "IO91", "G1XYZ MSG HELLO", stop);
            var received = await DecodeSlotsAsync(stock, message, mode, count, stop);
            if (!received.Any(frame => frame.From == "M0ABC" && frame.To == "G1XYZ") ||
                !string.Concat(received.Select(frame => frame.Text)).Contains("HELLO", StringComparison.Ordinal))
                throw new InvalidDataException($"The stock JS8 decoder did not recover the gfsk8 test message in mode {mode}.");
        }
        await CheckMixedSpeedsAsync(stock, executable, directory, stop);
        foreach (int mode in new[] { 0, 1 })
        {
            const string piece = "QWXZY0123?@/+(B)";
            string command = HfCommandParts.Compose("G1XYZ", new("PART", "C29BA65081FD", "33A990FE", 3, 1, piece));
            string wav = Path.Combine(directory, $"part-{mode}.wav");
            int frames = await clean.EncodeMessageAsync(wav, mode, 1500, "M0ABC", "IO91", command, stop);
            var decoded = await DecodeSlotsAsync(clean, wav, mode, frames, stop);
            string text = string.Concat(decoded.Where(frame => frame.OffsetHz is > 1490 and < 1510).Select(frame => frame.Text));
            if (frames > 8 || !text.Contains(command, StringComparison.Ordinal))
                throw new InvalidDataException($"Command part failed waveform round-trip in mode {mode}.");
        }
        const string device = "{0.0.0.00000000}.{01234567-89AB-CDEF-0123-456789ABCDEF}";
        var station = new Js8StationSettings("M0ABC", "IO91", device, device, "VOX", "", .2m, 0, 1500, false,
            Info: "ft-450 dipole").Validate();
        string cq = Path.Combine(directory, "cq.wav");
        const string callingStation = "IK0CHU", locator = "JN62AB";
        string cqCommand = $"@ALLCALL {Js8CallClient.ComposeCq(locator)}";
        int cqFrames = await clean.EncodeMessageAsync(cq, 0, 1500, callingStation, locator, cqCommand, stop);
        const string expectedCq = "IK0CHU: @ALLCALL CQ CQ CQ JN62";
        var heardCq = await clean.DecodeWavAsync(cq, 0, 1500, stop);
        var stockCq = await stock.DecodeWavAsync(cq, 0, 1500, stop);
        if (cqFrames != 1 || !heardCq.Any(frame => frame.Type == 3 && frame.From == callingStation && frame.Text.Trim() == expectedCq) ||
            !stockCq.Any(frame => frame.Type == 3 && frame.From == callingStation && frame.Text.Trim() == expectedCq))
            throw new InvalidDataException("Both decoders must recover the same complete single-frame @ALLCALL CQ.");

        string response = Path.Combine(directory, "cq-response.wav");
        int replyFrames = await clean.EncodeMessageAsync(response, 0, 1500, station.Callsign, station.Grid,
            Js8CallClient.ComposeCqReply("G1XYZ", -12, station), stop);
        var receivedReply = await DecodeSlotsAsync(stock, response, 0, replyFrames, stop);
        string replyText = string.Concat(receivedReply.Where(frame => frame.OffsetHz is > 1490 and < 1510).Select(frame => frame.Text));
        if (!replyText.StartsWith("M0ABC: G1XYZ", StringComparison.Ordinal) ||
            !replyText.Contains("TU 4 CQ SNR -12 GRID IO91 FT-450 DIPOLE", StringComparison.Ordinal))
            throw new InvalidDataException($"The reference JS8Call PHY did not recover the directed CQ reply: {replyText}");
        Console.WriteLine("gfsk8-modem-clean and the reference JS8Call PHY interoperated offline in all five modes, including a directed Normal-mode CQ reply.");
    }

    private static async Task CheckMixedSpeedsAsync(Js8PhyClient encoder, string executable, string directory, CancellationToken stop)
    {
        int[] modes = [0, 4, 1, 2, 8];
        const string payload = "01ABab23CDcd";
        const int rate = Js8ReceiveSlots.SampleRate;
        var mix = new short[30 * rate];
        var lanes = modes.Select(mode => new Js8ReceiveSlots(mode)).ToArray();
        for (int index = 0; index < modes.Length; index++)
        {
            string path = Path.Combine(directory, $"mix-{modes[index]}.wav");
            await encoder.EncodeWavAsync(path, modes[index], 650 + 400 * index, payload, 3, stop);
            byte[] wav = File.ReadAllBytes(path);
            for (int sample = 0; sample < (wav.Length - 44) / sizeof(short); sample++)
            {
                short next = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + sample * sizeof(short)));
                mix[sample] += (short)(next / 4);
            }
        }

        var slots = modes.Select(_ => new List<Js8ReceiveSlot>()).ToArray();
        for (int offset = 0; offset < mix.Length; offset += rate / 5)
        {
            var time = DateTimeOffset.UnixEpoch.AddMilliseconds(120_000 + offset / (rate / 1000));
            for (int index = 0; index < lanes.Length; index++)
                lanes[index].Add(mix.AsSpan(offset, rate / 5), time, slots[index].Add);
        }
        // Replay the shared audio independently through all five mode decoders.
        await using var decoder = new Js8ReceiveDecoder(executable, _ => { }, useClean: true);
        for (int index = 0; index < modes.Length; index++)
        {
            int hz = 650 + 400 * index;
            var frames = await decoder.DecodeAsync(slots[index][0], modes[index], hz, stop);
            if (!frames.Any(frame => frame.Frame == payload && Math.Abs(frame.OffsetHz - hz) < 6))
                throw new InvalidDataException($"Mixed audio did not decode JS8 speed {modes[index]}.");
        }
        Console.WriteLine("All five JS8 speeds decoded from one mixed audio stream.");
    }

    private static async Task<List<Js8PhyFrame>> DecodeSlotsAsync(Js8PhyClient worker, string path, int mode, int count, CancellationToken stop)
    {
        byte[] wav = await File.ReadAllBytesAsync(path, stop);
        int slotBytes = new Js8ReceiveSlots(mode).PeriodSeconds * 12_000 * sizeof(short);
        if (count < 1 || wav.Length != 44 + count * slotBytes) throw new InvalidDataException("Invalid gfsk8 transmit WAV.");
        var received = new List<Js8PhyFrame>();
        string slotPath = Path.ChangeExtension(path, "slot.wav");
        for (int index = 0; index < count; index++)
        {
            byte[] slot = new byte[44 + slotBytes];
            wav.AsSpan(0, 44).CopyTo(slot);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(slot.AsSpan(4), 36 + slotBytes);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(slot.AsSpan(40), slotBytes);
            wav.AsSpan(44 + index * slotBytes, slotBytes).CopyTo(slot.AsSpan(44));
            await File.WriteAllBytesAsync(slotPath, slot, stop);
            received.AddRange(await worker.DecodeWavAsync(slotPath, mode, 1500, stop));
        }
        return received;
    }
}
