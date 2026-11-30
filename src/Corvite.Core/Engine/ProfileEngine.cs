using Corvite.Core.Catalog;
using Corvite.Core.Hardware;

namespace Corvite.Core.Engine;

/// <summary>
/// Pure calculation layer (TZ sections 7.2, 7.4, 8): visibility by hardware, laptop limits,
/// risk zones, profile presets, FPS gain estimate and overall risk. No UI, no system access.
/// Toggles are stored as 0/1, sliders as their real value.
/// </summary>
public static class ProfileEngine
{
    public const string Custom = "custom";
    public static readonly string[] ProfileIds = { "stock", "safe", "game", "quiet", "max" };

    /// <summary>Sliders whose maximum is halved on laptops (TZ 7.4).</summary>
    private static readonly HashSet<string> OcIds = new()
    { "ppt", "boost", "tlim", "gpow", "gcore", "gmem", "gtemp", "co", "pl2", "uvi" };

    /// <summary>Processor limits that need a kernel driver: they have no sliders, the Processor page shows the tuning guide instead.</summary>
    private static readonly HashSet<string> CpuGuided = new() { "ppt", "boost", "tlim", "co", "pbo", "pl2", "uvi" };

    /// <summary>GPU switches that cannot be written from here (temperature target, Reflex, AMD Anti-Lag): the Graphics page shows the guide instead.</summary>
    private static readonly HashSet<string> GpuGuided = new() { "gtemp", "refl", "antil" };

    /// <summary>Driver-profile switches written through NVIDIA's NVAPI: they exist for NVIDIA cards only.</summary>
    private static readonly HashSet<string> NvidiaDriverProfile = new() { "gpm", "lowlat", "shader" };

    public static bool IsVisible(TweakDef d, HardwareProfile hw)
    {
        if (d.Section == Section.Cpu && CpuGuided.Contains(d.Id)) return false;
        if (GpuGuided.Contains(d.Id)) return false;
        if (NvidiaDriverProfile.Contains(d.Id) && hw.Gpu != GpuVendor.Nvidia) return false;
        if (d.Section == Section.Gpu && hw.Gpu is GpuVendor.IntelArc or GpuVendor.Unknown) return false;
        return d.Vendor switch
        {
            Vendor.Any => true,
            Vendor.AmdCpu => hw.Cpu == CpuVendor.Amd,
            Vendor.IntelCpu => hw.Cpu == CpuVendor.Intel,
            Vendor.NvidiaGpu => hw.Gpu == GpuVendor.Nvidia,
            Vendor.AmdGpu => hw.Gpu == GpuVendor.Amd,
            _ => true
        };
    }

    /// <summary>Effective slider maximum: roughly halved for overclock sliders on laptops.</summary>
    public static double EffectiveMax(TweakDef d, PlatformKind p)
    {
        if (d.IsToggle || p != PlatformKind.Laptop || !OcIds.Contains(d.Id)) return d.Max;
        var span = Math.Floor((d.Max - d.Min) * 0.5 / d.Step) * d.Step;
        return d.Min + Math.Max(d.Step, span);
    }

    /// <summary>Slider position 0..1 within the effective range.</summary>
    public static double PositionOf(TweakDef d, double value, PlatformKind p)
    {
        var max = EffectiveMax(d, p);
        return max <= d.Min ? 0 : (value - d.Min) / (max - d.Min);
    }

    public static double ValueFromPosition(TweakDef d, double t, PlatformKind p)
    {
        var max = EffectiveMax(d, p);
        var n = Math.Round(t * (max - d.Min) / d.Step, MidpointRounding.AwayFromZero);
        return Math.Min(max, d.Min + n * d.Step);
    }

    /// <summary>0 = green, 1 = yellow, 2 = red. PC: 50/80 %, laptop: 35/65 %.</summary>
    public static int ZoneOf(double t, PlatformKind p)
    {
        var (a, b) = p == PlatformKind.Laptop ? (0.35, 0.65) : (0.5, 0.8);
        return t < a ? 0 : t < b ? 1 : 2;
    }

    /// <summary>Slider position scaled by the tweak's risk weight: what the zones and the risk score are computed from.</summary>
    public static double RiskPos(TweakDef d, double value, PlatformKind p) => PositionOf(d, value, p) * d.RiskScale;

    /// <summary>Zone of a slider value (0 green, 1 yellow, 2 red), taking the tweak's risk weight into account.</summary>
    public static int ZoneOfValue(TweakDef d, double value, PlatformKind p) => ZoneOf(RiskPos(d, value, p), p);

    /// <summary>A slider counts as changed when it is above its Windows default (for most sliders that is the minimum).</summary>
    public static bool IsActive(TweakDef d, double value) => d.IsToggle ? value >= 0.5 : value > d.DefaultValue + 1e-9;

    /// <summary>"Leave this one as it is on the machine": a preset value that the caller replaces with the saved original.</summary>
    public const double Keep = double.NaN;

    /// <summary>
    /// Sliders whose presets are not a share of the range. Order: safe, game, max, quiet; NaN = keep the original.
    /// Process priority never goes above High; boost mode and energy preference stay untouched on laptops except in Maximum;
    /// the efficiency cap is used only by "Quiet & cool".
    /// </summary>
    private static double[]? Fixed(string id, bool laptop) => id switch
    {
        "prio" => new[] { 1.0, 2, 2, Keep },
        "bmode" => laptop ? new[] { Keep, Keep, 2, Keep } : new[] { Keep, 2.0, 2, Keep },
        "epp" => laptop ? new[] { Keep, Keep, 80, Keep } : new[] { Keep, 80.0, 100, Keep },
        "gcap" => new[] { Keep, Keep, Keep, 15 },
        // GPU overclock: only from the card's own reference values (see GpuPreset), never a blind share of the range
        "gpow" or "gcore" or "gmem" => new[] { Keep, Keep, Keep, Keep },
        _ => null
    };

    /// <summary>
    /// NVIDIA power limit / core / memory offsets of a profile, taken from the graphics card reference list (the same numbers as the
    /// tuning guide: Safe, Gaming, Maximum). Unknown cards and laptop GPUs get nothing: blind offsets are how drivers crash.
    /// </summary>
    public static Dictionary<string, double> GpuPreset(string profile, PlatformKind p, string gpuName) =>
        // "Safe" promises no overclocking, so it leaves the card alone; Gaming / Maximum use the guide's columns of the same name
        profile == "quiet" ? QuietGpu(p, gpuName) : GpuStep(profile switch { "game" => 1, "max" => 2, _ => -1 }, p, gpuName);

    /// <summary>"Quiet & cool": the clock cap plus the card's Safe core offset, so the capped clock is reached at a lower voltage.</summary>
    private static Dictionary<string, double> QuietGpu(PlatformKind p, string gpuName)
    {
        var o = GpuStep(0, p, gpuName);
        o.Remove("gpow"); o.Remove("gmem");
        return o;
    }

    /// <summary>One column of the card's reference values (0 Safe, 1 Gaming, 2 Maximum); empty for unknown and laptop GPUs.</summary>
    public static Dictionary<string, double> GpuStep(int idx, PlatformKind p, string gpuName)
    {
        var o = new Dictionary<string, double>();
        if (idx is < 0 or > 2 || p == PlatformKind.Laptop || gpuName.Contains("Laptop", StringComparison.OrdinalIgnoreCase)) return o;
        var g = GpuDb.Detect(gpuName);
        if (g is not { IsNvidia: true }) return o;
        var (pow, core, mem) = GpuGuide.NvidiaSteps(g);
        o["gpow"] = pow[idx]; o["gcore"] = core[idx]; o["gmem"] = mem[idx];
        return o;
    }

    /// <summary>Profile preset for every tweak in the catalog (guard tweaks keep their defaults).</summary>
    public static Dictionary<string, double> Preset(string profile, PlatformKind p, string gpuName = "")
    {
        var laptop = p == PlatformKind.Laptop;
        double pos = profile switch
        {
            "safe" => laptop ? 0.15 : 0.20,
            "game" => laptop ? 0.30 : 0.50,
            "max" => laptop ? 0.55 : 0.85,
            _ => 0
        };
        var quiet = profile == "quiet";   // Quiet & cool: Safe switches, every other slider left as it is
        var o = new Dictionary<string, double>();
        foreach (var d in TweakCatalog.All)
        {
            if (d.IsGuard) { o[d.Id] = d.IsToggle ? (d.DefaultOn ? 1 : 0) : d.DefaultValue; continue; }
            if (d.IsToggle)
            {
                bool on = profile switch { "stock" => false, "safe" or "quiet" => d.Risk == 0, "game" => d.Risk <= 1, _ => true };
                o[d.Id] = on ? 1 : 0;
            }
            else if (Fixed(d.Id, laptop) is { } f)
                o[d.Id] = profile switch { "safe" => f[0], "game" => f[1], "max" => f[2], "quiet" => f[3], _ => d.DefaultValue };
            else o[d.Id] = quiet ? Keep : ValueFromPosition(d, pos, p);
        }
        foreach (var kv in GpuPreset(profile, p, gpuName)) o[kv.Key] = kv.Value;
        foreach (var d in TweakCatalog.All.Where(d => !d.IsToggle && !double.IsNaN(o[d.Id])))
            o[d.Id] = Math.Clamp(o[d.Id], d.Min, EffectiveMax(d, p));
        return o;
    }

    /// <summary>Returns the id of the profile that exactly matches the state, or "custom".</summary>
    public static string DetectProfile(IReadOnlyDictionary<string, double> state, PlatformKind p)
    {
        foreach (var id in ProfileIds)
        {
            var pr = Preset(id, p);
            if (TweakCatalog.All.Where(d => !d.IsGuard && !double.IsNaN(pr[d.Id])).All(d => Math.Abs(pr[d.Id] - state[d.Id]) < 1e-9)) return id;
        }
        return Custom;
    }

    private static IEnumerable<TweakDef> Scored(HardwareProfile hw) =>
        TweakCatalog.All.Where(d => !d.IsGuard && IsVisible(d, hw));

    /// <summary>Estimated FPS gain range, smoothed by 20·(1−e^(−x/20)) so it stays below ~20 %.</summary>
    public static (double Lo, double Hi) Gain(IReadOnlyDictionary<string, double> s, HardwareProfile hw, PlatformKind p)
    {
        double lo = 0, hi = 0;
        foreach (var d in Scored(hw))
        {
            var v = s[d.Id];
            if (!IsActive(d, v)) continue;
            var k = d.IsToggle ? 1 : GainShare(d, v, p);
            lo += d.FpsMin * k; hi += d.FpsMax * k;
        }
        static double F(double x) => 20 * (1 - Math.Exp(-x / 20));
        return (F(lo), F(hi));
    }

    /// <summary>Share 0..1 of a slider's FPS effect: distance from the Windows default to the top of the range.</summary>
    public static double GainShare(TweakDef d, double v, PlatformKind p)
    {
        var max = EffectiveMax(d, p);
        return max <= d.DefaultValue ? 0 : Math.Clamp((v - d.DefaultValue) / (max - d.DefaultValue), 0, 1);
    }

    /// <summary>Overall risk 0..1: 0.6·max + 0.4·mean of active params, ×1.3 on laptops.</summary>
    public static double RiskScore(IReadOnlyDictionary<string, double> s, HardwareProfile hw, PlatformKind p)
    {
        double mx = 0, sum = 0; int n = 0;
        foreach (var d in Scored(hw))
        {
            var v = s[d.Id];
            if (!IsActive(d, v)) continue;
            var r = d.IsToggle ? new[] { 0.12, 0.4, 0.8 }[d.Risk] : RiskPos(d, v, p);
            mx = Math.Max(mx, r); sum += r; n++;
        }
        if (n == 0) return 0;
        return Math.Min(1, (0.6 * mx + 0.4 * sum / n) * (p == PlatformKind.Laptop ? 1.3 : 1));
    }

    /// <summary>0..3 → resource keys tot.0..tot.3 (Low / Moderate / Elevated / High).</summary>
    public static int RiskLevel(double score) => score < .3 ? 0 : score < .55 ? 1 : score < .75 ? 2 : 3;

    /// <summary>Tweaks in the red zone among the given ids (used for the confirmation dialog and the AI advisor).</summary>
    public static bool IsRed(TweakDef d, double value, PlatformKind p) =>
        !d.IsGuard && (d.IsToggle ? value >= 0.5 && d.Risk == 2 : ZoneOfValue(d, value, p) == 2);
}
