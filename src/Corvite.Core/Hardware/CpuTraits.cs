namespace Corvite.Core.Hardware;

/// <summary>Facts about the installed processor that change what is safe or useful to tweak.</summary>
public static class CpuTraits
{
    /// <summary>
    /// Ryzen 9 X3D with two CCDs (7900X3D, 7950X3D, 9900X3D, 9950X3D). AMD's chipset driver parks the CCD without the extra cache
    /// while a game runs and needs the Balanced plan to do it, so "all cores unparked" and Ultimate Performance cost FPS there.
    /// </summary>
    public static bool IsDualCcdX3d(string cpuName) => CpuDb.Detect(cpuName, false) is { X3d: true, C: >= 12 };

    /// <summary>Maximum junction temperature from the processor list, or null when the CPU is not in it.</summary>
    public static int? Tjmax(string cpuName, bool laptop) =>
        (CpuDb.Detect(cpuName, laptop) ?? CpuDb.Detect(cpuName, !laptop)) is { J: > 0 } c ? c.J : null;
}
