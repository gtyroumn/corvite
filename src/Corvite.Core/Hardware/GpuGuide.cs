namespace Corvite.Core.Hardware;

/// <summary>
/// Reference values for tuning a graphics card. Rules, not measurements: they start from the stock state and step away from it
/// in small, commonly stable increments. For NVIDIA, power limit and clock offsets can be applied by Corvite itself (sliders on the
/// same page); everything else is entered by the user in the driver program.
/// </summary>
public static class GpuGuide
{
    private const string Minus = "−";

    /// <summary>
    /// NVIDIA reference steps (Safe, Gaming, Maximum): power limit %, core offset MHz, memory offset MHz (Afterburner units).
    /// Shared by the guide table and the profiles, so a profile never applies more than the guide shows for this card.
    /// </summary>
    public static (int[] Power, int[] Core, int[] Mem) NvidiaSteps(GpuEntry g)
    {
        var core = g.S switch
        {
            "nv10" => new[] { 50, 100, 150 },
            "nv40" => new[] { 50, 120, 180 },
            "nv50" => new[] { 75, 150, 200 },
            _ => new[] { 30, 75, 120 }           // GTX 16, RTX 20, RTX 30
        };
        var mem = g.Mem switch
        {
            "GDDR5" => new[] { 200, 400, 600 },
            "GDDR5X" => new[] { 250, 500, 750 },
            "GDDR6X" => new[] { 200, 400, 600 },
            "GDDR7" => new[] { 200, 400, 600 },
            _ => new[] { 250, 500, 800 }         // GDDR6
        };
        return (new[] { 100, 105, 110 }, core, mem);
    }

    public static Guide For(GpuEntry g, Func<string, string> t)
    {
        var mhz = t("mhz");
        var rows = new List<GuideRow>();
        var notes = new List<string>();
        string where;
        string[] steps;

        if (g.IsNvidia)
        {
            where = "gg.w.nv";
            steps = new[] { "gg.s.nv1", "gg.s.nv2", "gg.s.nv3", "gg.s.nv4", "gg.s.nv5", "gg.s.nv6" };
            var (pw, core, mem) = NvidiaSteps(g);
            rows.Add(new GuideRow("gg.p.pow", $"{pw[0]} %", $"{pw[1]} %", $"{pw[2]} %"));
            rows.Add(new GuideRow("gg.p.core", $"+{core[0]} {mhz}", $"+{core[1]} {mhz}", $"+{core[2]} {mhz}"));
            rows.Add(new GuideRow("gg.p.mem", $"+{mem[0]} {mhz}", $"+{mem[1]} {mhz}", $"+{mem[2]} {mhz}"));

            rows.Add(new GuideRow("gg.p.temp", "80 °C", "83 °C", "87 °C"));
            rows.Add(new GuideRow("gg.p.fan", t("gg.v.auto"), "70 °C → 60 %", "75 °C → 80 %"));
            rows.Add(new GuideRow("gg.p.pm", t("gg.v.opt"), t("gg.v.maxperf"), t("gg.v.maxperf")));
            rows.Add(new GuideRow("gg.p.ll", t("gg.v.off"), t("gg.v.on"), "Ultra"));
            rows.Add(new GuideRow("gg.p.sc", t("gg.v.def"), $"10 {t("gg.gb")}", $"100 {t("gg.gb")}"));

            notes.Add("gg.n.nv");
            if (g.Mem == "GDDR6X") notes.Add("gg.n.g6x");
            notes.Add("gg.n.reflex");
        }
        else
        {
            where = "gg.w.amd";
            steps = new[] { "gg.s.amd1", "gg.s.amd2", "gg.s.amd3", "gg.s.amd4", "gg.s.amd5", "gg.s.amd6" };
            var old = g.S is "amdgcn" or "amd5";
            rows.Add(new GuideRow("gg.p.pow", "0 %", old ? "+10 %" : "+5 %", old ? "+20 %" : "+15 %"));

            var (v1, v2, v3) = g.S is "amd7" or "amd9" ? (20, 40, 60) : (25, 50, 75);
            rows.Add(new GuideRow("gg.p.volt", $"{Minus}{v1} mV", $"{Minus}{v2} mV", $"{Minus}{v3} mV"));
            rows.Add(new GuideRow("gg.p.coreA", t("gg.v.stock"), $"+50 {mhz}", $"+100 {mhz}"));
            rows.Add(new GuideRow("gg.p.mem", t("gg.v.stock"), $"+50 {mhz}", g.Mem == "HBM2" ? $"+100 {mhz}" : $"+75 {mhz}"));
            if (g.S is "amd6" or "amd7" or "amd9")
                rows.Add(new GuideRow("gg.p.ft", t("gg.v.def"), "Fast Timing", "Fast Timing"));
            rows.Add(new GuideRow("gg.p.fan", t("gg.v.auto"), "70 °C → 60 %", "75 °C → 80 %"));
            rows.Add(new GuideRow("gg.p.al", t("gg.v.off"), t("gg.v.on"), t("gg.v.on")));
            rows.Add(new GuideRow("gg.p.scA", t("gg.v.amdopt"), t("gg.v.always"), t("gg.v.always")));
            if (g.S != "amdgcn")
                rows.Add(new GuideRow("gg.p.sam", "Auto", t("gg.v.on"), t("gg.v.on")));

            notes.Add("gg.n.amd");
        }

        notes.Add("cg.n.how");
        notes.Add("gg.n.warn");
        return new Guide(rows, notes, where, steps);
    }
}
