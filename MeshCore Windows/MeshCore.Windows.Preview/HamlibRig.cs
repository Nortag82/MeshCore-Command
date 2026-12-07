using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed class HamlibRig : IDisposable
{
    internal const int YaesuFt450Model = 1027;
    private const string Prompt = "Rig command: ";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);
    private static readonly Regex ModelRow = new(@"^\s*(\d+)\s{2,}(.+?)\s{2,}(.+?)\s+\S+\s{2,}\S+\s+RIG_MODEL_", RegexOptions.CultureInvariant);
    private readonly Js8StationSettings _station;
    private readonly bool _tunerSession;
    private Process? _process;

    internal sealed record Model(int Id, string Name)
    {
        public override string ToString() => Name;
    }

    private static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "hamlib");

    internal static IReadOnlyList<Model> Models()
    {
        string catalog = Path.Combine(DirectoryPath, "models.txt");
        return File.Exists(catalog) ? ParseModels(File.ReadLines(catalog)) : [];
    }

    internal static IReadOnlyList<Model> ParseModels(IEnumerable<string> rows) => rows.Select(row => ModelRow.Match(row))
        .Where(match => match.Success && int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) >= 1000)
        .Select(match => new Model(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            $"{match.Groups[2].Value} {match.Groups[3].Value}"))
        .OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    internal HamlibRig(Js8StationSettings station, bool testDummy = false, bool tunerSession = false)
    {
        _station = station;
        _tunerSession = tunerSession;
        if (tunerSession && station.HamlibModel != YaesuFt450Model)
            throw new InvalidOperationException("Antenna tuning is available for the Yaesu FT-450.");
        if (!testDummy && station.HamlibModel < 1000)
            throw new InvalidOperationException("Select a physical Hamlib radio.");
        Open();
    }

    private void Open()
    {
        string executable = Path.Combine(DirectoryPath, "rigctl.exe");
        if (!File.Exists(executable)) throw new IOException("The bundled Hamlib runtime is missing. Reinstall MeshCore Command.");
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = DirectoryPath, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add($"--model={_station.HamlibModel}");
        if (_station.CatPort.Length > 0) start.ArgumentList.Add($"--rig-file={_station.CatPort}");
        if (_station.CatBaud != 0) start.ArgumentList.Add($"--serial-speed={_station.CatBaud}");
        if (_station.DisableCatFlowControl) start.ArgumentList.Add("--set-conf=serial_handshake=None");
        if (_station.Ptt == "CAT" || _tunerSession) start.ArgumentList.Add("--ptt-type=RIG");
        if (_tunerSession) start.ArgumentList.Add("--set-conf=cache_timeout=0");

        _process = Process.Start(start) ?? throw new IOException("Could not start Hamlib.");
        try
        {
            _process.BeginErrorReadLine();
            ReadPrompt();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Tune(int dialHz)
    {
        if (_station.Ptt == "CAT") RequirePtt("0");
        Set(FormattableString.Invariant($"F {dialHz}"));
        RequireDial(dialHz);
    }

    internal bool TuneAntenna(CancellationToken stop)
    {
        if (!_tunerSession) throw new InvalidOperationException("Open a CAT tuner session before tuning.");
        CheckTransmitDial(_station.DialHz);
        stop.ThrowIfCancellationRequested();
        Set("U TUNER 1");
        return RunTunerCycle(
            start: () => Set("U TUNER 2"),
            isTransmitting: () => Value("t", "PTT") switch
            {
                "0" => false,
                "1" => true,
                _ => throw new IOException("Hamlib returned an unknown transmit state.")
            },
            abort: () =>
            {
                try { Set("U TUNER 0"); }
                catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException or Win32Exception) { }
                SetPtt(false);
            }, stop);
    }

    internal static bool RunTunerCycle(Action start, Func<bool> isTransmitting, Action abort, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        try
        {
            // The radio controls the carrier. Wait for CAT to confirm RX before allowing JS8 TX.
            start();
            var elapsed = Stopwatch.StartNew();
            bool sawCarrier = false;
            while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                stop.ThrowIfCancellationRequested();
                bool transmitting = isTransmitting();
                if (!transmitting && (sawCarrier || elapsed.Elapsed >= TimeSpan.FromSeconds(2)))
                    return sawCarrier;
                sawCarrier |= transmitting;
                stop.WaitHandle.WaitOne(150);
            }
            throw new TimeoutException("The antenna tuner did not return to receive in time.");
        }
        catch
        {
            abort();
            throw;
        }
    }

    internal void CheckTransmitDial(int dialHz)
    {
        if (_station.Ptt == "CAT" || _tunerSession) RequirePtt("0");
        if (Value("s", "Split") != "0")
            throw new InvalidOperationException("Turn Split off on the radio before transmitting with HFLink.");
        RequireDial(dialHz);
    }

    private void RequireDial(int dialHz)
    {
        if (ReadDialHz() != dialHz)
            throw new IOException("Radio dial readback did not match HFLink. Re-select the band in HFLink Settings.");
    }

    internal decimal ReadDialHz()
    {
        string frequency = Value("f", "Frequency");
        if (!decimal.TryParse(frequency, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal hz))
            throw new IOException("Hamlib returned an invalid frequency.");
        return hz;
    }

    internal void SetPtt(bool asserted)
    {
        if (asserted)
        {
            Set("T 1");
            RequirePtt("1");
            return;
        }

        try { ReleasePtt(); }
        catch (Exception first) when (first is IOException or TimeoutException or InvalidOperationException or Win32Exception)
        {
            try
            {
                // Reopen to resynchronize the command stream before retrying RX.
                Dispose();
                Open();
                ReleasePtt();
            }
            catch (Exception second) when (second is IOException or TimeoutException or InvalidOperationException or Win32Exception)
            {
                throw new HfCatReleaseException("Hamlib", second);
            }
        }
    }

    private void ReleasePtt()
    {
        Set("T 0");
        RequirePtt("0");
    }

    private void RequirePtt(string expected)
    {
        if (Value("t", "PTT") != expected)
            throw new IOException($"Hamlib did not confirm {(expected == "0" ? "receive" : "transmit")}.");
    }

    private void Set(string command)
    {
        if (Exchange(command).Length != 0) throw new IOException("Hamlib rejected a radio control command.");
    }

    private string Value(string command, string label)
    {
        string response = Exchange(command);
        string prefix = label + ": ";
        if (!response.StartsWith(prefix, StringComparison.Ordinal))
            throw new IOException($"Hamlib could not read {label} from the radio.");
        return response.Split('\n', 2)[0][prefix.Length..].Trim();
    }

    private string Exchange(string command)
    {
        using var timeout = new CancellationTokenSource(CommandTimeout);
        try
        {
            _process!.StandardInput.WriteLineAsync(command.AsMemory(), timeout.Token).WaitAsync(timeout.Token).GetAwaiter().GetResult();
            return ReadPromptAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("Hamlib did not respond. Check the radio model, CAT port and baud rate.");
        }
    }

    private void ReadPrompt()
    {
        using var timeout = new CancellationTokenSource(CommandTimeout);
        try { ReadPromptAsync(timeout.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw new TimeoutException("Hamlib could not open the CAT connection."); }
    }

    private async Task<string> ReadPromptAsync(CancellationToken stop)
    {
        var response = new StringBuilder();
        var buffer = new char[256];
        while (response.Length < 8192)
        {
            int count = await _process!.StandardOutput.ReadAsync(buffer.AsMemory(), stop).AsTask().WaitAsync(stop).ConfigureAwait(false);
            if (count == 0) break;
            response.Append(buffer, 0, count);
            string text = response.ToString();
            if (text.EndsWith(Prompt, StringComparison.Ordinal)) return text[..^Prompt.Length].Trim();
        }
        throw new IOException("Hamlib could not communicate with the radio. Check the selected model and CAT connection.");
    }

    public void Dispose()
    {
        if (_process is not { } process) return;
        _process = null;
        using (process)
        {
            try
            {
                if (process.HasExited) return;
                process.StandardInput.Dispose();
                if (!process.WaitForExit(300))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(500);
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
    }
}
