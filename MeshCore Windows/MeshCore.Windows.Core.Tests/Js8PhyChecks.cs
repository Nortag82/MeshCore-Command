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
            byte[] wav = await File.ReadAllBytesAsync(message, stop);
            int slotBytes = new Js8ReceiveSlots(mode).PeriodSeconds * 12_000 * sizeof(short);
            if (count < 1 || wav.Length != 44 + count * slotBytes) throw new InvalidDataException("Invalid gfsk8 transmit WAV.");
            var received = new List<Js8PhyFrame>();
            for (int index = 0; index < count; index++)
            {
                byte[] slot = new byte[44 + slotBytes];
                wav.AsSpan(0, 44).CopyTo(slot);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(slot.AsSpan(4), 36 + slotBytes);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(slot.AsSpan(40), slotBytes);
                wav.AsSpan(44 + index * slotBytes, slotBytes).CopyTo(slot.AsSpan(44));
                string slotPath = Path.Combine(directory, $"clean-{mode}-{index}.wav");
                await File.WriteAllBytesAsync(slotPath, slot, stop);
                received.AddRange(await stock.DecodeWavAsync(slotPath, mode, 1500, stop));
            }
            if (!received.Any(frame => frame.From == "M0ABC" && frame.To == "G1XYZ") ||
                !string.Concat(received.Select(frame => frame.Text)).Contains("HELLO", StringComparison.Ordinal))
                throw new InvalidDataException($"The stock JS8 decoder did not recover the gfsk8 test message in mode {mode}.");
        }
        Console.WriteLine("gfsk8-modem-clean and the reference JS8Call PHY interoperated offline in all five modes.");
    }
}
