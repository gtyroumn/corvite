using Corvite.Tweaks.Tweaks;

namespace Corvite.Tweaks;

public enum ScanStop { Ceiling, DriverTrouble, GameClosed, Cancelled, Unsupported }

public sealed record ScanProgress(int OffsetMhz, int Step, int Steps, int LoadedSeconds, int HoldSeconds, uint? Load, string Note);

/// <param name="Recommended">Offset to apply (MHz): the last step that passed, minus a safety margin.</param>
public sealed record ScanResult(ScanStop Stop, int Recommended, int LastGood, int StartOffset);

/// <summary>
/// NVIDIA core clock scanner. The user plays (or runs a benchmark) while Corvite raises the core offset in small steps. A step
/// passes after it has held <see cref="HoldSeconds"/> under real GPU load without a driver reset (Display 4101) or an NVIDIA
/// driver error. The first failure ends the scan; the recommendation is the last good step minus a margin.
/// The scanner always puts the starting offset back: the result is applied through the normal Apply, so it can be undone.
/// </summary>
public sealed class OcScanner
{
    public int StepMhz { get; init; } = 15;
    public int HoldSeconds { get; init; } = 60;
    public int MarginMhz { get; init; } = 30;
    /// <summary>Highest offset to try (the card's "Maximum" reference value, limited by what the driver allows).</summary>
    public int CeilingMhz { get; init; } = 150;
    /// <summary>GPU load (%) that counts as "under test"; time below it is not counted.</summary>
    public uint MinLoad { get; init; } = 80;

    public async Task<ScanResult> RunAsync(Func<bool> gameAlive, IProgress<ScanProgress> progress, CancellationToken ct)
    {
        var start = NvGpu.CoreOffset();
        if (start == null) return new ScanResult(ScanStop.Unsupported, 0, 0, 0);
        var ceiling = Math.Min(CeilingMhz, NvGpu.CoreOffsetMax() ?? CeilingMhz);
        var lastGood = start.Value;
        var offset = start.Value;
        var steps = Math.Max(1, (ceiling - start.Value + StepMhz - 1) / StepMhz);
        var step = 0;
        ScanStop stop;

        try
        {
            while (true)
            {
                if (offset + StepMhz > ceiling) { stop = ScanStop.Ceiling; break; }
                offset += StepMhz; step++;
                if (!NvGpu.SetCoreOffset(offset, out var err)) { Log.Info("scan: set offset failed: " + err); stop = ScanStop.DriverTrouble; break; }
                Log.Info($"scan: testing +{offset} MHz");
                var since = DateTime.Now.AddSeconds(-2);
                var loaded = 0;
                ScanStop? fail = null;
                while (loaded < HoldSeconds)
                {
                    await Task.Delay(1000, ct);
                    if (!gameAlive()) { fail = ScanStop.GameClosed; break; }
                    var s = NvGpu.Status();
                    if (s.Load is uint l && l >= MinLoad) loaded++;
                    // a driver reset drops the offset back to 0 and briefly makes NVML fail
                    if (NvGpu.CoreOffset() is int now && now != offset) { fail = ScanStop.DriverTrouble; break; }
                    if (loaded % 10 == 0 && StabilityLog.HasGpuTrouble(StabilityLog.Since(since))) { fail = ScanStop.DriverTrouble; break; }
                    progress.Report(new ScanProgress(offset, step, steps, loaded, HoldSeconds, s.Load, s.Load is uint x && x < MinLoad ? "low-load" : ""));
                }
                if (fail == null && StabilityLog.HasGpuTrouble(StabilityLog.Since(since))) fail = ScanStop.DriverTrouble;
                if (fail != null) { stop = fail.Value; break; }
                lastGood = offset;
            }
        }
        catch (OperationCanceledException) { stop = ScanStop.Cancelled; }
        finally
        {
            NvGpu.SetCoreOffset(start.Value, out _);
        }

        var margin = stop == ScanStop.Ceiling ? StepMhz : MarginMhz;
        var rec = lastGood <= start.Value ? start.Value : Math.Max(start.Value, lastGood - margin);
        Log.Info($"scan finished: {stop}, last good +{lastGood}, recommended +{rec}");
        return new ScanResult(stop, rec, lastGood, start.Value);
    }
}
