using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Corvite.Core.Hardware;

namespace Corvite.Tweaks.Tweaks;

/// <summary>
/// Power scheme access through powrprof.dll (the API behind powercfg). Reading a value this way takes microseconds, where every
/// powercfg call started a process; start-up used to spend seconds on it.
/// </summary>
internal static class Power
{
    public const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");

    // processor power settings used by Corvite (powercfg aliases in comments)
    public static readonly Guid CpMinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");      // CPMINCORES
    public static readonly Guid ProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c"); // PROCTHROTTLEMIN
    public static readonly Guid PerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");   // PERFBOOSTMODE
    public static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");         // PERFEPP

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint v);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint v);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint v);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint v);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    public static string? ActiveGuid()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStructure<Guid>(p).ToString(); }
            finally { LocalFree(p); }
        }
        catch { return null; }
    }

    public static bool SetActive(string scheme)
    {
        if (!Guid.TryParse(scheme, out var g)) return false;
        return PowerSetActiveScheme(IntPtr.Zero, ref g) == 0;
    }

    /// <summary>(ac, dc) of a processor setting in the given scheme.</summary>
    public static (int Ac, int Dc)? Query(string scheme, Guid setting)
    {
        if (!Guid.TryParse(scheme, out var g)) return null;
        var sub = SubProcessor;
        if (PowerReadACValueIndex(IntPtr.Zero, ref g, ref sub, ref setting, out var ac) != 0) return null;
        if (PowerReadDCValueIndex(IntPtr.Zero, ref g, ref sub, ref setting, out var dc) != 0) return null;
        return ((int)ac, (int)dc);
    }

    /// <summary>Writes the AC value and (when given) the DC value, then re-activates the scheme if it is the active one so the change takes effect.</summary>
    public static bool Set(string scheme, Guid setting, int ac, int? dc)
    {
        if (!Guid.TryParse(scheme, out var g)) return false;
        var sub = SubProcessor;
        var ok = PowerWriteACValueIndex(IntPtr.Zero, ref g, ref sub, ref setting, (uint)ac) == 0;
        if (dc is int d) ok &= PowerWriteDCValueIndex(IntPtr.Zero, ref g, ref sub, ref setting, (uint)d) == 0;
        if (ok && string.Equals(ActiveGuid(), g.ToString(), StringComparison.OrdinalIgnoreCase)) ok &= PowerSetActiveScheme(IntPtr.Zero, ref g) == 0;
        return ok;
    }
}

/// <summary>
/// Ultimate Performance power plan. The previous plan is remembered and brought back on Off / Restore.
/// Not offered on dual-CCD Ryzen X3D: AMD's driver needs the Balanced plan to keep games on the V-Cache cores.
/// </summary>
internal sealed class PlanTweak : ITweak, IConditionalTweak
{
    public string Id => "plan";
    public bool RequiresReboot => false;

    public bool IsApplicable(HardwareInfo hw) => !CpuTraits.IsDualCcdX3d(hw.CpuName);

    public double? Read()
    {
        var g = Power.ActiveGuid();
        if (g == null) return null;
        // Ultimate is a duplicated scheme with its own GUID: recognise it by the remembered id or by the original GUID.
        var ours = StateStore.Get("plan.ours");
        return g == Power.Ultimate || (ours != null && g == ours) ? 1 : 0;
    }

    public string Capture() => Power.ActiveGuid() ?? "";

    public TweakResult Apply(double value)
    {
        if (value < 0.5)
        {
            var prev = StateStore.Get("plan.prev");
            return string.IsNullOrEmpty(prev) ? TweakResult.Success : Restore(prev);
        }
        var cur = Power.ActiveGuid();
        var ours = StateStore.Get("plan.ours");
        if (cur != null && cur != ours && cur != Power.Ultimate) StateStore.Set("plan.prev", cur);

        if (Power.SetActive(Power.Ultimate)) { StateStore.Set("plan.ours", Power.Ultimate); return TweakResult.Success; }
        if (ours != null && Power.SetActive(ours)) return TweakResult.Success;

        // The scheme is hidden until it is duplicated once (rare, so the console tool is fine here).
        var d = Proc.Run("powercfg", $"/duplicatescheme {Power.Ultimate}");
        var m = Regex.Match(d.Out, @"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
        if (!d.Ok || !m.Success) return TweakResult.Fail("powercfg: " + (d.Err + d.Out).Trim());
        var id = m.Value.ToLowerInvariant();
        if (!Power.SetActive(id)) return TweakResult.Fail("could not activate the Ultimate Performance plan");
        StateStore.Set("plan.ours", id);
        return TweakResult.Success;
    }

    public TweakResult Restore(string captured)
    {
        if (string.IsNullOrWhiteSpace(captured)) return TweakResult.Success;
        return Power.SetActive(captured) ? TweakResult.Success : TweakResult.Fail("could not activate power plan " + captured);
    }
}

/// <summary>
/// Processor setting inside the active power scheme (core parking, minimum state, boost mode, energy preference).
/// acOnly: only the plugged-in value is changed, battery behaviour stays as Windows set it.
/// </summary>
internal sealed class PowerValueTweak : ITweak, IConditionalTweak
{
    private readonly Guid _setting;
    private readonly Func<double, int> _toIndex;
    private readonly Func<int, double> _fromIndex;
    private readonly bool _acOnly;
    private readonly Func<HardwareInfo, bool>? _applies;
    public string Id { get; }
    public bool RequiresReboot => false;

    public PowerValueTweak(string id, Guid setting, Func<double, int> toIndex, Func<int, double> fromIndex,
                           bool acOnly = false, Func<HardwareInfo, bool>? applies = null)
    { Id = id; _setting = setting; _toIndex = toIndex; _fromIndex = fromIndex; _acOnly = acOnly; _applies = applies; }

    public bool IsApplicable(HardwareInfo hw) => _applies?.Invoke(hw) ?? true;

    public double? Read()
    {
        var g = Power.ActiveGuid();
        if (g == null) return null;
        var q = Power.Query(g, _setting);
        return q == null ? null : _fromIndex(q.Value.Ac);
    }

    public string Capture()
    {
        var g = Power.ActiveGuid();
        var q = g == null ? null : Power.Query(g, _setting);
        return q == null || g == null ? "" : $"{g}|{q.Value.Ac}|{q.Value.Dc}";
    }

    public TweakResult Apply(double value)
    {
        var g = Power.ActiveGuid();
        if (g == null) return TweakResult.Fail("no active power scheme");
        var idx = _toIndex(value);
        return Power.Set(g, _setting, idx, _acOnly ? null : idx) ? TweakResult.Success : TweakResult.Fail("power setting could not be written");
    }

    public TweakResult Restore(string captured)
    {
        var p = captured.Split('|');
        if (p.Length != 3 || !int.TryParse(p[1], out var ac) || !int.TryParse(p[2], out var dc)) return TweakResult.Success;
        return Power.Set(p[0], _setting, ac, dc) ? TweakResult.Success : TweakResult.Fail("power setting could not be written");
    }
}

/// <summary>SysMain service: ON = stopped and disabled. Offered on SSD only.</summary>
internal sealed class SysMainTweak : ITweak, IConditionalTweak
{
    private const string Key = @"SYSTEM\CurrentControlSet\Services\SysMain";
    public string Id => "sysmain";
    public bool RequiresReboot => false;

    public bool IsApplicable(HardwareInfo hw) => hw.DiskIsSsd;

    public double? Read()
    {
        if (!Reg.TryGet("HKLM", Key, "Start", out var v, out _)) return null;
        return Reg.Eq(v, 4) ? 1 : 0;
    }

    public string Capture() => Reg.ToJson(new[] { Reg.Snap("HKLM", Key, "Start") });

    public TweakResult Apply(double value)
    {
        try
        {
            if (value >= 0.5)
            {
                Reg.Set("HKLM", Key, "Start", 4, Microsoft.Win32.RegistryValueKind.DWord);
                Proc.Run("sc", "stop SysMain");
            }
            else
            {
                Reg.Set("HKLM", Key, "Start", 2, Microsoft.Win32.RegistryValueKind.DWord);
                Proc.Run("sc", "start SysMain");
            }
            return TweakResult.Success;
        }
        catch (Exception ex) { return TweakResult.Fail(ex.Message); }
    }

    public TweakResult Restore(string captured)
    {
        try
        {
            var snaps = Reg.FromJson(captured);
            foreach (var s in snaps) Reg.RestoreSnap(s);
            if (snaps.Count > 0 && snaps[0].E && snaps[0].V != "4") Proc.Run("sc", "start SysMain");
            return TweakResult.Success;
        }
        catch (Exception ex) { return TweakResult.Fail(ex.Message); }
    }
}

/// <summary>TRIM: ON = delete notifications (TRIM) enabled for NTFS.</summary>
internal sealed class TrimTweak : ITweak, IConditionalTweak
{
    public string Id => "trim";
    public bool RequiresReboot => false;

    public bool IsApplicable(HardwareInfo hw) => hw.DiskIsSsd;

    public double? Read()
    {
        var r = Proc.Run("fsutil", "behavior query DisableDeleteNotify");
        if (!r.Ok) return null;
        // Output contains "NTFS DisableDeleteNotify = 0 ..." (text is localized, digit is not).
        var m = System.Text.RegularExpressions.Regex.Match(r.Out, @"=\s*(\d)");
        if (!m.Success) return null;
        return m.Groups[1].Value == "0" ? 1 : 0;
    }

    public string Capture() => (Read() ?? 1).ToString("0");

    public TweakResult Apply(double value)
    {
        var r = Proc.Run("fsutil", $"behavior set DisableDeleteNotify {(value >= 0.5 ? 0 : 1)}");
        return r.Ok ? TweakResult.Success : TweakResult.Fail("fsutil: " + (r.Err + r.Out).Trim());
    }

    public TweakResult Restore(string captured) => Apply(captured == "1" ? 1 : 0);
}
