using Corvite.Core.Hardware;

namespace Corvite.Tweaks.Tweaks;

public static class TweakRegistry
{
    /// <summary>Every tweak that has a real implementation. Order = apply order (plan first, reboot-bound last).</summary>
    public static IReadOnlyList<ITweak> CreateAll()
    {
        var list = new List<ITweak>
        {
            new PlanTweak(),
            // dual-CCD X3D: AMD's driver parks the non-V-Cache CCD during games; forcing every core awake defeats it
            new PowerValueTweak("park", Power.CpMinCores, v => v >= 0.5 ? 100 : 0, i => i >= 100 ? 1 : 0,
                applies: hw => !CpuTraits.IsDualCcdX3d(hw.CpuName)),
            new PowerValueTweak("minst", Power.ProcThrottleMin, v => (int)Math.Round(v), i => i),
            // boost mode: 0 off, 1 enabled, 2 aggressive (3..6 are the "efficient" variants, shown as their plain level)
            new PowerValueTweak("bmode", Power.PerfBoostMode, v => v >= 1.5 ? 2 : v >= 0.5 ? 1 : 0,
                i => i switch { 0 => 0, 1 or 3 => 1, _ => 2 }, acOnly: true),
            // energy performance preference: Windows 0 = performance, 100 = saving; the slider shows the performance share
            new PowerValueTweak("epp", Power.PerfEpp, v => 100 - (int)Math.Round(v), i => 100 - Math.Clamp(i, 0, 100), acOnly: true),
        };
        list.AddRange(RegTweakFactory.Create());
        list.Add(new SysMainTweak());
        list.Add(new NvmlPowerTweak());
        list.Add(new NvmlOffsetTweak(false));
        list.Add(new NvmlOffsetTweak(true));
        list.Add(new NvmlClockCapTweak());
        // NVIDIA global driver profile (NVAPI): power management mode "prefer maximum performance", max pre-rendered frames 1, unlimited shader cache
        list.Add(new NvDrsTweak("gpm", 0x1057EB71, 1));
        list.Add(new NvDrsTweak("lowlat", 0x007BA09E, 1));
        list.Add(new NvDrsTweak("shader", 0x00AC8497, 0xFFFFFFFF));
        list.Add(new TcpAutoTweak());
        list.Add(new DnsTweak());
        foreach (var id in new[] { "prio", "standby", "aggr", "tmp", "upd", "idx", "focus", "kill", "bgcap" }) list.Add(new SessionSettingTweak(id));
        list.Add(new TrimTweak());
        // Reboot-bound last so everything else is already applied if something goes wrong.
        var late = new[] { "timer", "hags", "fast" };
        return list.Where(t => !late.Contains(t.Id)).Concat(late.SelectMany(id => list.Where(t => t.Id == id))).ToList();
    }
}
