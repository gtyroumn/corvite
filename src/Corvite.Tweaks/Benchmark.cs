using System.Diagnostics;
using System.Globalization;

namespace Corvite.Tweaks;

/// <summary>One frame-time capture. FrameTimes in milliseconds, in the order the frames were presented.</summary>
public sealed record BenchResult(
    string Game, DateTime When, int Seconds, int Frames,
    double AvgFps, double Low1Fps, double Low01Fps, double P99Ms, double? GpuBusyPct,
    IReadOnlyList<double> FrameTimes);

/// <summary>
/// Frame-time capture with Intel's PresentMon (MIT licence, ETW based: nothing is injected into the game, so anti-cheat is not
/// involved). Corvite starts the console tool for one process, waits for the timed capture to finish and reads the CSV.
/// </summary>
public static class Benchmark
{
    public static string ToolDir => Path.Combine(AppPaths.DataDir, "Tools");

    /// <summary>PresentMon next to Corvite.exe or in %ProgramData%\Corvite\Tools (the app unpacks its bundled copy there).</summary>
    public static string? FindPresentMon()
    {
        foreach (var dir in new[] { AppContext.BaseDirectory, ToolDir })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                var f = Directory.EnumerateFiles(dir, "PresentMon*.exe").OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (f != null) return f;
            }
            catch { /* ignore */ }
        }
        return null;
    }

    /// <summary>Captures <paramref name="seconds"/> of frames of the given process. Throws with a readable message on failure.</summary>
    public static async Task<BenchResult> CaptureAsync(string processName, int seconds, CancellationToken ct)
    {
        var exe = FindPresentMon() ?? throw new InvalidOperationException("PresentMon not found");
        AppPaths.Ensure(ToolDir);
        var csv = Path.Combine(ToolDir, $"capture-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        var name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName : processName + ".exe";
        var args = $"--process_name \"{name}\" --output_file \"{csv}\" --timed {seconds} --terminate_after_timed " +
                   "--no_console_stats --session_name Corvite --stop_existing_session";
        Log.Info($"benchmark: {Path.GetFileName(exe)} {args}");

        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("PresentMon did not start");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 45));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* ignore */ }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("PresentMon did not finish");
        }
        var msg = ((await errTask) + (await outTask)).Trim();
        if (!File.Exists(csv)) throw new InvalidOperationException(msg.Length > 0 ? msg : "no frames captured (is the game running?)");
        try { return Parse(File.ReadAllLines(csv), processName, seconds); }
        finally { try { File.Delete(csv); } catch { /* ignore */ } }
    }

    /// <summary>Reads a PresentMon CSV (1.x or 2.x columns). Public for tests.</summary>
    public static BenchResult Parse(IReadOnlyList<string> lines, string game, int seconds)
    {
        if (lines.Count < 2) throw new InvalidOperationException("no frames captured (is the game running?)");
        var head = lines[0].Split(',');
        int Col(params string[] names)
        {
            foreach (var n in names)
            {
                var i = Array.FindIndex(head, h => h.Trim().Equals(n, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) return i;
            }
            return -1;
        }
        var ft = Col("MsBetweenPresents", "FrameTime");
        if (ft < 0) throw new InvalidOperationException("unknown PresentMon output format");
        var busy = Col("MsGPUBusy", "GPUBusy");

        var frames = new List<double>();
        double busySum = 0; int busyN = 0;
        foreach (var line in lines.Skip(1))
        {
            var c = line.Split(',');
            if (c.Length <= ft || !double.TryParse(c[ft], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms <= 0 || ms > 5000) continue;
            frames.Add(ms);
            if (busy >= 0 && c.Length > busy && double.TryParse(c[busy], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)) { busySum += b; busyN++; }
        }
        return Summarise(frames, game, seconds, busyN > 0 ? busySum / busyN : null);
    }

    public static BenchResult Summarise(List<double> frames, string game, int seconds, double? meanBusyMs)
    {
        if (frames.Count < 30) throw new InvalidOperationException("too few frames captured (is the game in the foreground?)");
        var mean = frames.Average();
        var sorted = frames.OrderBy(x => x).ToList();
        double Pct(double q) => sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Count) - 1, 0, sorted.Count - 1)];
        var p99 = Pct(0.99);
        var p999 = Pct(0.999);
        return new BenchResult(game, DateTime.Now, seconds, frames.Count,
            1000 / mean, 1000 / p99, 1000 / p999, p99,
            meanBusyMs is double b ? Math.Clamp(b / mean * 100, 0, 100) : null, frames);
    }
}
