using System.Runtime.InteropServices;
using Corvite.Core.Catalog;
using Corvite.Core.Hardware;

namespace Corvite.Tweaks.Tweaks;

/// <summary>
/// Thin wrapper over NVML (nvml.dll, shipped with the NVIDIA driver). Every export is resolved at run time, so a missing
/// driver or an older driver without a function simply makes that tweak unavailable. NVML settings are not persistent:
/// they reset on reboot or driver reload, which is the safe behaviour for overclocking.
/// </summary>
internal static class Nvml
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DHandle(uint index, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetU(IntPtr dev, out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DConstr(IntPtr dev, out uint min, out uint max);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DSetU(IntPtr dev, uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetI(IntPtr dev, out int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DSetI(IntPtr dev, int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DMinMax(IntPtr dev, out int min, out int max);

    private static readonly object Gate = new();
    private static bool _tried;
    private static IntPtr _lib, _dev;

    private static DGetU? _getLimit, _getDefault;
    private static DConstr? _constraints;
    private static DSetU? _setLimit;
    private static DGetI? _getGpc, _getMem;
    private static DSetI? _setGpc, _setMem;
    private static DMinMax? _rangeGpc, _rangeMem;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetU64(IntPtr dev, out ulong v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DUtil(IntPtr dev, out Utilization u);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DClock(IntPtr dev, int type, out uint mhz);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DLock(IntPtr dev, uint min, uint max);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DReset(IntPtr dev);

    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu; public uint Memory; }

    private static DGetU64? _reasons;
    private static DUtil? _util;
    private static DClock? _clock, _maxClock, _temp;
    private static DGetU? _powerUse;
    private static DLock? _lock;
    private static DReset? _unlock;

    private static T? Fn<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

    public static bool Ready
    {
        get
        {
            lock (Gate)
            {
                if (_tried) return _dev != IntPtr.Zero;
                _tried = true;
                try
                {
                    var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    var found = new[] { Path.Combine(sys, "nvml.dll"), Path.Combine(pf, @"NVIDIA Corporation\NVSMI\nvml.dll") }
                        .Any(p => File.Exists(p) && NativeLibrary.TryLoad(p, out _lib));
                    if (!found) return false;

                    var init = Fn<DInit>("nvmlInit_v2");
                    var handle = Fn<DHandle>("nvmlDeviceGetHandleByIndex_v2");
                    if (init == null || handle == null || init() != 0 || handle(0, out _dev) != 0) { _dev = IntPtr.Zero; return false; }

                    _getLimit = Fn<DGetU>("nvmlDeviceGetPowerManagementLimit");
                    _getDefault = Fn<DGetU>("nvmlDeviceGetPowerManagementDefaultLimit");
                    _constraints = Fn<DConstr>("nvmlDeviceGetPowerManagementLimitConstraints");
                    _setLimit = Fn<DSetU>("nvmlDeviceSetPowerManagementLimit");
                    _getGpc = Fn<DGetI>("nvmlDeviceGetGpcClkVfOffset");
                    _setGpc = Fn<DSetI>("nvmlDeviceSetGpcClkVfOffset");
                    _getMem = Fn<DGetI>("nvmlDeviceGetMemClkVfOffset");
                    _setMem = Fn<DSetI>("nvmlDeviceSetMemClkVfOffset");
                    _rangeGpc = Fn<DMinMax>("nvmlDeviceGetGpcClkMinMaxVfOffset");
                    _rangeMem = Fn<DMinMax>("nvmlDeviceGetMemClkMinMaxVfOffset");
                    // the "throttle reasons" export was renamed to "event reasons" in newer drivers; same bit mask
                    _reasons = Fn<DGetU64>("nvmlDeviceGetCurrentClocksEventReasons") ?? Fn<DGetU64>("nvmlDeviceGetCurrentClocksThrottleReasons");
                    _util = Fn<DUtil>("nvmlDeviceGetUtilizationRates");
                    _clock = Fn<DClock>("nvmlDeviceGetClockInfo");
                    _maxClock = Fn<DClock>("nvmlDeviceGetMaxClockInfo");
                    _temp = Fn<DClock>("nvmlDeviceGetTemperature");
                    _powerUse = Fn<DGetU>("nvmlDeviceGetPowerUsage");
                    _lock = Fn<DLock>("nvmlDeviceSetGpuLockedClocks");
                    _unlock = Fn<DReset>("nvmlDeviceResetGpuLockedClocks");
                    return true;
                }
                catch (Exception ex) { Log.Info("NVML init failed: " + ex.Message); _dev = IntPtr.Zero; return false; }
            }
        }
    }

    // ---- power limit (mW)
    public static bool PowerSupported => Ready && _getLimit != null && _getDefault != null && _constraints != null && _setLimit != null
                                         && _getLimit(_dev, out _) == 0 && _getDefault(_dev, out var d) == 0 && d > 0;
    public static uint? PowerLimit() => Ready && _getLimit != null && _getLimit(_dev, out var v) == 0 ? v : null;
    public static uint? PowerDefault() => Ready && _getDefault != null && _getDefault(_dev, out var v) == 0 ? v : null;
    public static (uint Min, uint Max)? PowerRange() => Ready && _constraints != null && _constraints(_dev, out var a, out var b) == 0 ? (a, b) : null;
    public static int SetPower(uint mw) => _setLimit!(_dev, mw);

    // ---- clock offsets (MHz, as NVML reports them)
    public static bool OffsetSupported(bool mem) => Ready && (mem ? _getMem : _getGpc) is { } g && g(_dev, out _) == 0 && (mem ? _setMem : _setGpc) != null;
    public static int? Offset(bool mem) => Ready && (mem ? _getMem : _getGpc) is { } g && g(_dev, out var v) == 0 ? v : null;
    public static (int Min, int Max)? OffsetRange(bool mem) => Ready && (mem ? _rangeMem : _rangeGpc) is { } r && r(_dev, out var a, out var b) == 0 ? (a, b) : null;
    public static int SetOffset(bool mem, int mhz) => (mem ? _setMem : _setGpc)!(_dev, mhz);

    // ---- live state (graphics clock = type 0, GPU core temperature sensor = 0)
    public static ulong? Reasons() => Ready && _reasons != null && _reasons(_dev, out var v) == 0 ? v : null;
    public static uint? Util() => Ready && _util != null && _util(_dev, out var u) == 0 ? u.Gpu : null;
    public static uint? Clock() => Ready && _clock != null && _clock(_dev, 0, out var v) == 0 ? v : null;
    public static uint? MaxClock() => Ready && _maxClock != null && _maxClock(_dev, 0, out var v) == 0 && v > 0 ? v : null;
    public static uint? Temp() => Ready && _temp != null && _temp(_dev, 0, out var v) == 0 ? v : null;
    public static uint? PowerUse() => Ready && _powerUse != null && _powerUse(_dev, out var v) == 0 ? v : null;

    // ---- locked clocks (efficiency mode)
    public static bool LockSupported => Ready && _lock != null && _unlock != null && MaxClock() != null;
    public static int LockClocks(uint min, uint max) => _lock!(_dev, min, max);
    public static int UnlockClocks() => _unlock!(_dev);

    public static string Err(int code) => code switch
    {
        3 => "not supported by this GPU/driver",
        4 => "administrator rights required",
        2 => "invalid value",
        _ => $"NVML error {code}"
    };
}

internal sealed class NvmlPowerTweak : ITweak, IConditionalTweak
{
    public string Id => "gpow";
    public bool RequiresReboot => false;
    public bool IsApplicable(HardwareInfo hw) => hw.GpuBrand == GpuVendor.Nvidia && Nvml.PowerSupported;

    public double? Read()
    {
        var cur = Nvml.PowerLimit(); var def = Nvml.PowerDefault();
        return cur == null || def == null || def == 0 ? null : Math.Round(cur.Value * 100.0 / def.Value);
    }

    public string Capture() => Nvml.PowerLimit()?.ToString() ?? "";

    public TweakResult Apply(double value)
    {
        var def = Nvml.PowerDefault(); var range = Nvml.PowerRange();
        if (def == null || range == null) return TweakResult.Fail("power limit not readable");
        var target = (uint)Math.Round(def.Value * value / 100.0);
        if (target > range.Value.Max) return TweakResult.Fail($"this GPU allows at most {range.Value.Max * 100.0 / def.Value:0}%");
        if (target < range.Value.Min) target = range.Value.Min;
        var r = Nvml.SetPower(target);
        return r == 0 ? TweakResult.Success : TweakResult.Fail(Nvml.Err(r));
    }

    public TweakResult Restore(string captured)
    {
        if (!uint.TryParse(captured, out var mw)) return TweakResult.Success;
        var r = Nvml.SetPower(mw);
        return r == 0 ? TweakResult.Success : TweakResult.Fail(Nvml.Err(r));
    }
}

/// <summary>
/// Core / memory clock offset. Core: slider MHz = NVML offset. Memory: the slider uses the effective (marketing) rate like
/// MSI Afterburner, NVML works in the real clock, which is half of it on GDDR6/6X, hence the factor 2.
/// </summary>
internal sealed class NvmlOffsetTweak : ITweak, IConditionalTweak
{
    private readonly bool _mem;
    public string Id { get; }
    public bool RequiresReboot => false;
    public NvmlOffsetTweak(bool mem) { _mem = mem; Id = mem ? "gmem" : "gcore"; }

    private double Factor => _mem ? 2 : 1;

    public bool IsApplicable(HardwareInfo hw) => hw.GpuBrand == GpuVendor.Nvidia && Nvml.OffsetSupported(_mem);

    public double? Read() => Nvml.Offset(_mem) is int o ? o * Factor : null;
    public string Capture() => Nvml.Offset(_mem)?.ToString() ?? "";

    public TweakResult Apply(double value)
    {
        var nv = (int)Math.Round(value / Factor);
        var range = Nvml.OffsetRange(_mem);
        if (range != null && nv > range.Value.Max) return TweakResult.Fail($"this GPU allows at most +{range.Value.Max * Factor:0} MHz");
        var r = Nvml.SetOffset(_mem, nv);
        return r == 0 ? TweakResult.Success : TweakResult.Fail(Nvml.Err(r));
    }

    public TweakResult Restore(string captured)
    {
        if (!int.TryParse(captured, out var o)) return TweakResult.Success;
        var r = Nvml.SetOffset(_mem, o);
        return r == 0 ? TweakResult.Success : TweakResult.Fail(Nvml.Err(r));
    }
}

/// <summary>
/// Efficiency mode: caps the graphics clock N % below the card's maximum boost clock (NVML locked clocks, like nvidia-smi -lgc).
/// Together with a core offset the card reaches that clock at a lower voltage: less power and heat for a small FPS cost.
/// NVML has no getter for the lock, so the value is remembered together with the boot time (a reboot clears the lock).
/// </summary>
internal sealed class NvmlClockCapTweak : ITweak, IConditionalTweak
{
    public string Id => "gcap";
    public bool RequiresReboot => false;
    public bool IsApplicable(HardwareInfo hw) => hw.GpuBrand == GpuVendor.Nvidia && Nvml.LockSupported;

    /// <summary>Boot time (UTC ticks). Computed from the uptime, so two calls differ by milliseconds; compared with a tolerance.</summary>
    private static long BootTicks => (DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64)).Ticks;
    private static string Boot => BootTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static bool SameBoot(string? saved) =>
        long.TryParse(saved, out var t) && Math.Abs(t - BootTicks) < TimeSpan.FromMinutes(2).Ticks;

    public double? Read()
    {
        if (!SameBoot(StateStore.Get("gcap.boot"))) return 0;
        return double.TryParse(StateStore.Get("gcap"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public string Capture() => (Read() ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public TweakResult Apply(double value)
    {
        int r;
        if (value <= 0) r = Nvml.UnlockClocks();
        else
        {
            var max = Nvml.MaxClock();
            if (max == null) return TweakResult.Fail("maximum clock not readable");
            r = Nvml.LockClocks(0, (uint)Math.Round(max.Value * (1 - value / 100.0)));
        }
        if (r != 0) return TweakResult.Fail(Nvml.Err(r));
        StateStore.Set("gcap", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        StateStore.Set("gcap.boot", Boot);
        return TweakResult.Success;
    }

    public TweakResult Restore(string captured) =>
        Apply(double.TryParse(captured, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);
}

public static class NvmlProbe
{
    public static bool Present() => Nvml.Ready;
}

/// <summary>What holds the GPU clock back right now (NVML clock event reasons, simplified).</summary>
public enum GpuLimit { Unknown, Idle, Power, Thermal, Voltage, Other }

public sealed record GpuStatus(uint? ClockMhz, uint? MaxClockMhz, uint? Load, uint? TempC, double? PowerW, double? PowerLimitW, GpuLimit Limit);

/// <summary>Read-only NVIDIA state for the UI and the overclock scanner.</summary>
public static class NvGpu
{
    public static bool Present => Nvml.Ready;

    public static GpuStatus Status()
    {
        if (!Nvml.Ready) return new GpuStatus(null, null, null, null, null, null, GpuLimit.Unknown);
        var r = Nvml.Reasons();
        var limit = r switch
        {
            null => GpuLimit.Unknown,
            var x when (x & 0x60) != 0 || (x & 0x08) != 0 && (x & 0x80) == 0 => GpuLimit.Thermal,   // sw/hw thermal, hw slowdown
            var x when (x & 0x84) != 0 => GpuLimit.Power,                                           // sw power cap, power brake
            var x when (x & 0x01) != 0 => GpuLimit.Idle,
            0 => GpuLimit.Voltage,    // under load with no reason set: boost ends at the voltage/frequency curve
            _ => GpuLimit.Other
        };
        var p = Nvml.PowerUse(); var pl = Nvml.PowerLimit();
        return new GpuStatus(Nvml.Clock(), Nvml.MaxClock(), Nvml.Util(), Nvml.Temp(),
            p == null ? null : p.Value / 1000.0, pl == null ? null : pl.Value / 1000.0, limit);
    }

    /// <summary>Core clock offset in MHz, or null when this card/driver does not allow it.</summary>
    public static int? CoreOffset() => Nvml.OffsetSupported(false) ? Nvml.Offset(false) : null;
    public static int? CoreOffsetMax() => Nvml.OffsetRange(false)?.Max;

    public static bool SetCoreOffset(int mhz, out string error)
    {
        var r = Nvml.SetOffset(false, mhz);
        error = r == 0 ? "" : Nvml.Err(r);
        return r == 0;
    }
}
