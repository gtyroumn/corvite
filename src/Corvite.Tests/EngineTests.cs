using System.Globalization;
using Corvite.Core.Ai;
using Corvite.Core.Catalog;
using Corvite.Core.Engine;
using Corvite.Core.Hardware;
using Corvite.Tweaks;

namespace Corvite.Tests;

public class PresetTests
{
    private static TweakDef Def(string id) => TweakCatalog.All.First(d => d.Id == id);

    [Theory]
    [InlineData("safe")]
    [InlineData("game")]
    [InlineData("max")]
    public void Unknown_gpu_gets_no_overclock(string profile)
    {
        var p = ProfileEngine.Preset(profile, PlatformKind.Pc, "Some Unknown GPU");
        Assert.True(double.IsNaN(p["gcore"]));
        Assert.True(double.IsNaN(p["gmem"]));
        Assert.True(double.IsNaN(p["gpow"]));
    }

    [Fact]
    public void Known_gpu_uses_the_guide_values()
    {
        var name = "NVIDIA GeForce RTX 4070";
        var g = GpuDb.Detect(name)!;
        var (pow, core, mem) = GpuGuide.NvidiaSteps(g);
        var max = ProfileEngine.Preset("max", PlatformKind.Pc, name);
        Assert.Equal(core[2], max["gcore"]);
        Assert.Equal(mem[2], max["gmem"]);
        Assert.Equal(pow[2], max["gpow"]);
        Assert.Equal(core[1], ProfileEngine.Preset("game", PlatformKind.Pc, name)["gcore"]);
        Assert.True(double.IsNaN(ProfileEngine.Preset("safe", PlatformKind.Pc, name)["gcore"]));   // "Safe" means no overclock
    }

    [Fact]
    public void Laptop_gpu_is_never_overclocked_by_a_profile()
    {
        var p = ProfileEngine.Preset("max", PlatformKind.Pc, "NVIDIA GeForce RTX 4070 Laptop GPU");
        Assert.True(double.IsNaN(p["gcore"]));
    }

    [Fact]
    public void Priority_never_goes_above_high()
    {
        Assert.Equal(2, Def("prio").Max);
        foreach (var pr in ProfileEngine.ProfileIds)
        {
            var v = ProfileEngine.Preset(pr, PlatformKind.Pc)["prio"];
            if (!double.IsNaN(v)) Assert.InRange(v, 0, 2);   // NaN = keep the machine's own value
        }
    }

    [Fact]
    public void Quiet_profile_caps_the_clock_and_never_raises_power()
    {
        var name = "NVIDIA GeForce RTX 4070";
        var q = ProfileEngine.Preset("quiet", PlatformKind.Pc, name);
        Assert.Equal(15, q["gcap"]);
        Assert.True(double.IsNaN(q["gpow"]));
        Assert.True(double.IsNaN(q["gmem"]));
        Assert.Equal(GpuGuide.NvidiaSteps(GpuDb.Detect(name)!).Core[0], q["gcore"]);
    }

    [Fact]
    public void High_priority_is_yellow_not_red()
    {
        Assert.Equal(1, ProfileEngine.ZoneOfValue(Def("prio"), 2, PlatformKind.Pc));
        Assert.False(ProfileEngine.IsRed(Def("prio"), 2, PlatformKind.Pc));
    }

    [Fact]
    public void Efficiency_cap_is_always_green()
    {
        Assert.Equal(0, ProfileEngine.ZoneOfValue(Def("gcap"), 30, PlatformKind.Pc));
    }

    [Fact]
    public void Stock_state_has_no_gain_and_no_risk()
    {
        var hw = new HardwareProfile(CpuVendor.Amd, GpuVendor.Nvidia, 2);
        var s = ProfileEngine.Preset("stock", PlatformKind.Pc);
        Assert.Equal(0, ProfileEngine.RiskScore(s, hw, PlatformKind.Pc));
        Assert.Equal(0, ProfileEngine.Gain(s, hw, PlatformKind.Pc).Hi, 6);
    }

    [Fact]
    public void Advisor_never_proposes_blind_gpu_offsets()
    {
        var g = new Game("test", new System.Text.RegularExpressions.Regex("test"), true, new Dictionary<string, string>());
        var stock = ProfileEngine.Preset("stock", PlatformKind.Pc);
        var plan = Advisor.PlanForGame(g, 3, PlatformKind.Pc, _ => true, id => stock[id], "Unknown GPU");
        Assert.DoesNotContain(plan, c => c.Def.Id is "gcore" or "gmem" or "gpow");
        Assert.All(plan, c => Assert.False(ProfileEngine.IsRed(c.Def, c.To, PlatformKind.Pc)));
    }
}

public class CpuTraitTests
{
    [Theory]
    [InlineData("AMD Ryzen 9 7950X3D 16-Core Processor", true)]
    [InlineData("AMD Ryzen 9 9900X3D 12-Core Processor", true)]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", false)]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor", false)]
    [InlineData("Intel(R) Core(TM) i9-14900K", false)]
    public void Dual_ccd_x3d(string name, bool expected) => Assert.Equal(expected, CpuTraits.IsDualCcdX3d(name));

    [Fact]
    public void Tjmax_comes_from_the_list()
    {
        Assert.Equal(89, CpuTraits.Tjmax("AMD Ryzen 7 7800X3D 8-Core Processor", false));
        Assert.Equal(95, CpuTraits.Tjmax("AMD Ryzen 9 7950X 16-Core Processor", false));
    }
}

public class BenchmarkTests
{
    [Fact]
    public void Parses_presentmon_csv_and_computes_lows()
    {
        var lines = new List<string> { "Application,ProcessID,MsBetweenPresents,MsGPUBusy" };
        for (var i = 0; i < 990; i++) lines.Add($"game.exe,1,10.0,9.0");
        for (var i = 0; i < 10; i++) lines.Add($"game.exe,1,40.0,9.0");
        var r = Benchmark.Parse(lines, "game", 60);
        Assert.Equal(1000, r.Frames);
        Assert.Equal(1000 / 10.3, r.AvgFps, 3);
        Assert.Equal(100, r.Low1Fps, 3);       // 99th percentile frame is still 10 ms
        Assert.Equal(25, r.Low01Fps, 3);       // 99.9th percentile frame is 40 ms
        Assert.NotNull(r.GpuBusyPct);
    }

    [Fact]
    public void Understands_v2_column_names()
    {
        var lines = new List<string> { "Application,FrameTime,GPUBusy" };
        for (var i = 0; i < 100; i++) lines.Add(string.Format(CultureInfo.InvariantCulture, "g.exe,{0},5", 16.0));
        Assert.Equal(62.5, Benchmark.Parse(lines, "g", 30).AvgFps, 3);
    }

    [Fact]
    public void Too_few_frames_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => Benchmark.Parse(new[] { "MsBetweenPresents", "10" }, "g", 30));
}
