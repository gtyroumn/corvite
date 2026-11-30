using System.Diagnostics.Eventing.Reader;
using System.Globalization;

namespace Corvite.Tweaks;

/// <summary>Kinds of Windows events that point at an unstable overclock.</summary>
public enum StabilityEvent
{
    /// <summary>WHEA-Logger: the CPU, memory controller or PCIe reported a hardware error (corrected ones too).</summary>
    HardwareError,
    /// <summary>Kernel-Power 41: the PC restarted without shutting down cleanly (crash, freeze, power loss).</summary>
    UnexpectedRestart,
    /// <summary>Display 4101: the graphics driver stopped responding and was reset (TDR).</summary>
    DriverReset,
    /// <summary>nvlddmkm: an NVIDIA driver error (Xid), usually a too-high GPU clock or memory offset.</summary>
    NvidiaError
}

public sealed record StabilityHit(StabilityEvent Kind, DateTime When, int EventId);

/// <summary>
/// Reads the Windows System log for signs of instability after a change: hardware errors, unexpected restarts and graphics
/// driver resets. Free and driver-less: it is the same data Event Viewer shows.
/// </summary>
public static class StabilityLog
{
    public static IReadOnlyList<StabilityHit> Since(DateTime sinceLocal)
    {
        var res = new List<StabilityHit>();
        try
        {
            var t = sinceLocal.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            var xpath =
                "*[System[(Provider[@Name='Microsoft-Windows-WHEA-Logger']" +
                " or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)" +
                " or (Provider[@Name='Display'] and EventID=4101)" +
                " or Provider[@Name='nvlddmkm'])" +
                $" and TimeCreated[@SystemTime>='{t}']]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath));
            for (var e = reader.ReadEvent(); e != null && res.Count < 200; e = reader.ReadEvent())
            {
                using (e)
                {
                    var kind = e.ProviderName switch
                    {
                        "Microsoft-Windows-WHEA-Logger" => StabilityEvent.HardwareError,
                        "Microsoft-Windows-Kernel-Power" => StabilityEvent.UnexpectedRestart,
                        "Display" => StabilityEvent.DriverReset,
                        _ => StabilityEvent.NvidiaError
                    };
                    res.Add(new StabilityHit(kind, e.TimeCreated ?? DateTime.Now, e.Id));
                }
            }
        }
        catch (Exception ex) { Log.Info("stability log: " + ex.Message); }
        return res;
    }

    /// <summary>Events that mean the graphics overclock is not stable (the driver reset or reported an error).</summary>
    public static bool HasGpuTrouble(IEnumerable<StabilityHit> hits) =>
        hits.Any(h => h.Kind is StabilityEvent.DriverReset or StabilityEvent.NvidiaError);
}
