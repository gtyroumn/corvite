using System.Windows;
using System.Windows.Media;
using Corvite.App.Localization;
using Corvite.App.Theming;
using Corvite.Core.Ai;
using Corvite.Core.Catalog;
using Corvite.Core.Engine;
using Corvite.Tweaks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Corvite.App.ViewModels;

public sealed record DiffItem(string Name, string From, string To, bool Reboot, Brush ToBrush);

/// <summary>
/// Overview 2.0 and the shell bars: readiness score, measured gain, stability counters, watchdog status, the pending-change
/// summary with its preview, and "Apply &amp; benchmark".
/// </summary>
public partial class MainViewModel
{
    // ---------------------------------------------------------------- system check: readiness score
    /// <summary>
    /// Share of the advisor's generic game plan that is already in place on this machine (0..100). 100 = nothing left that Corvi
    /// would change for a typical game; it never counts red-zone values or locked settings.
    /// </summary>
    public int Readiness
    {
        get
        {
            var g = GameDb.All.FirstOrDefault(e => e.Id == "FPS") ?? GameDb.All.FirstOrDefault();
            if (g == null) return 100;
            var stock = ProfileEngine.Preset("stock", Platform);
            var total = Advisor.PlanForGame(g, Info.Tier, Platform, CanTouch, id => stock[id], Info.GpuName).Count;
            if (total == 0) return 100;
            var left = Advisor.PlanForGame(g, Info.Tier, Platform, CanTouch, id => _a[id], Info.GpuName).Count;
            return (int)Math.Round(100.0 * (total - Math.Min(left, total)) / total);
        }
    }
    public Brush ReadinessBrush => Readiness >= 80 ? Palette.Ok : Readiness >= 50 ? Palette.Warn : Palette.Hot;

    // ---------------------------------------------------------------- measured gain (Benchmark results)
    public bool HasMeasured => _bench is { RunA: not null, RunB: not null };
    public bool NoMeasured => !HasMeasured;
    private static string Signed(double v) => v.ToString("+0.0;−0.0;0") + "%";
    public string MeasuredAvg => HasMeasured ? Signed((_bench!.RunB!.AvgFps - _bench.RunA!.AvgFps) / _bench.RunA.AvgFps * 100) : "";
    public string MeasuredLow => HasMeasured ? Signed((_bench!.RunB!.Low1Fps - _bench.RunA!.Low1Fps) / _bench.RunA.Low1Fps * 100) : "";
    public string MeasuredLine => HasMeasured
        ? $"{_bench!.RunA!.Game} · {_bench.RunA.Seconds} s\n{_bench.RunA.AvgFps:0} → {_bench.RunB!.AvgFps:0} avg · {_bench.RunA.Low1Fps:0} → {_bench.RunB.Low1Fps:0} 1% low"
        : "";

    [RelayCommand] private void OpenBench() => Navigate(Section.Benchmark);

    public int HistDepth => _hist.Count;

    public void NotifyMeasured()
    {
        foreach (var n in new[] { nameof(HasMeasured), nameof(NoMeasured), nameof(MeasuredAvg), nameof(MeasuredLow), nameof(MeasuredLine) }) OnPropertyChanged(n);
    }

    // ---------------------------------------------------------------- stability card
    private DateTime _evChecked = DateTime.MinValue;
    private readonly DateTime _appStart = DateTime.Now;
    [ObservableProperty] private int _evWhea;
    [ObservableProperty] private int _evTdr;
    [ObservableProperty] private int _evRestart;

    /// <summary>Events are counted since the last apply (or since Corvite started).</summary>
    private DateTime EventsSince => _hist.Count > 0 ? _hist.Last().When : _appStart;

    private void RefreshStabilityCounts()
    {
        if (DateTime.Now - _evChecked < TimeSpan.FromSeconds(30)) return;
        _evChecked = DateTime.Now;
        var since = EventsSince;
        Task.Run(() => StabilityLog.Since(since)).ContinueWith(t => Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            EvWhea = t.Result.Count(e => e.Kind == StabilityEvent.HardwareError);
            EvTdr = t.Result.Count(e => e.Kind is StabilityEvent.DriverReset or StabilityEvent.NvidiaError);
            EvRestart = t.Result.Count(e => e.Kind == StabilityEvent.UnexpectedRestart);
            OnPropertyChanged(nameof(StableText)); OnPropertyChanged(nameof(StableBrush));
        }));
    }

    public string StableText => Loc.I[EvWhea + EvTdr + EvRestart == 0 ? "ov2.stable" : "ov2.events"];
    public Brush StableBrush => EvWhea + EvTdr + EvRestart == 0 ? Palette.Ok : Palette.Warn;

    public string CpuTempLine => LastSample?.CpuTemp is double c
        ? string.Format(Loc.I["ov2.cpuof"], Math.Round(c), Math.Round(CpuLimit + 3)) : Loc.I["ov2.cpuna"];
    public string CpuMargin => LastSample?.CpuTemp is double c ? (Math.Round(c - CpuLimit - 3)).ToString("+0;−0;0") : "";
    public string GpuTempLine
    {
        get
        {
            var s = LastSample;
            if (s?.GpuHotspot is double h) return string.Format(Loc.I["ov2.hotof"], Math.Round(h), GpuHotspotLimit);
            if (s?.GpuTemp is double g) return string.Format(Loc.I["ov2.gpuof"], Math.Round(g), Math.Round(GpuLimit));
            return Loc.I["ov2.gpuna"];
        }
    }
    public string GpuMargin
    {
        get
        {
            var s = LastSample;
            if (s?.GpuHotspot is double h) return Math.Round(h - GpuHotspotLimit).ToString("+0;−0;0");
            if (s?.GpuTemp is double g) return Math.Round(g - GpuLimit).ToString("+0;−0;0");
            return "";
        }
    }

    // ---------------------------------------------------------------- live strip
    private static string Join(params string?[] parts) => parts.Any(p => p != null) ? string.Join(" · ", parts.Where(p => p != null)) : "—";
    public string LiveCpu => LastSample is not { } s ? "—"
        : Join(s.CpuLoad is double l ? $"{l:0}%" : null, s.CpuClockMhz is double c && c > 0 ? $"{c / 1000:0.00} GHz" : null);
    public string LiveGpu => LastSample is not { } s ? "—"
        : Join(s.GpuLoad is double l ? $"{l:0}%" : null, s.GpuCoreMhz is double c && c > 0 ? $"{c:0} MHz" : null);
    public string LiveRam => LastSample == null ? "—" : $"{Loc.I["ov.of"]}{Math.Round(LastSample.RamTotalGb)} {Loc.I["gb"]}";

    /// <summary>The NVIDIA limit history (null for other cards).</summary>
    public GpuToolsVm? Gpu => GpuTools;
    public bool HasGpu => GpuTools != null;

    // ---------------------------------------------------------------- watchdog status (header pill)
    public string WatchText => _s["g_roll"] < 0.5 ? Loc.I["wd.st.off"]
        : _lastRollback is DateTime r ? string.Format(Loc.I["wd.st.rolled"], r.ToString("HH:mm"))
        : HasPushChanges ? Loc.I["wd.st.armed"] : Loc.I["wd.st.idle"];
    public Brush WatchBrush => _s["g_roll"] < 0.5 ? Palette.Stop : _lastRollback != null ? Palette.Warn : HasPushChanges ? Palette.AccentLight : Palette.Ok;
    private DateTime? _lastRollback;

    // ---------------------------------------------------------------- pending summary + preview
    public string PendingDetail
    {
        get
        {
            var ch = Changed();
            if (ch.Count == 0 || IsBusy) return "";
            var reboot = ch.Count(d => _engine.NeedsReboot(d.Id));
            var parts = new List<string>();
            if (reboot > 0) parts.Add(string.Format(Loc.I["pd.reboot"], reboot));
            parts.Add(Loc.I["pd.risk"] + " " + RiskWord.ToLowerInvariant());
            return "· " + string.Join(" · ", parts);
        }
    }
    public Brush PendingDot => HasChanges ? Palette.AccentLight : Palette.Ok;

    [ObservableProperty] private bool _diffOpen;
    public List<DiffItem> DiffItems => Changed().Select(d =>
    {
        var vm = _vms[d.Id];
        string Val(double v) => d.IsToggle ? Loc.I[v >= 0.5 ? "on" : "off"] : vm.FormatValue(v);
        return new DiffItem(vm.Title, Val(_a[d.Id]), Val(_s[d.Id]), _engine.NeedsReboot(d.Id),
            ProfileEngine.IsRed(d, _s[d.Id], Platform) ? Palette.Stop : Palette.AccentLight);
    }).ToList();

    [RelayCommand]
    private void DiffToggle()
    {
        if (!HasChanges) { DiffOpen = false; return; }
        DiffOpen = !DiffOpen;
        if (DiffOpen) { HistOpen = false; AiOpen = false; OnPropertyChanged(nameof(DiffItems)); }
    }

    // ---------------------------------------------------------------- apply & benchmark
    public bool CanApplyBench => CanApply && Bench.ToolReady;

    /// <summary>Capture A with the current settings, apply the pending changes, capture B: one click, the game keeps running.</summary>
    [RelayCommand]
    private async Task ApplyBench()
    {
        if (!CanApply) return;
        if (Changed().Any(d => ProfileEngine.IsRed(d, _s[d.Id], Platform))) { Toast(Loc.I["ab.red"]); return; }
        if (CurrentGameName == null) { Toast(Loc.I["ab.nogame"]); Navigate(Section.Benchmark); return; }
        Navigate(Section.Benchmark);
        await Bench.RunWithApply(DoApplyAsync);
    }

    // ---------------------------------------------------------------- profile details (mono line under the name)
    public string ProfileDetail(string id)
    {
        if (id is "stock" or "safe") return "";
        var pr = PresetFor(id);
        var parts = new List<string>();
        if (IsSupported("gcap") && pr["gcap"] > 0) parts.Add($"cap −{pr["gcap"]:0}%");
        if (IsSupported("gcore") && pr["gcore"] > BaseVal(TweakCatalog.All.First(d => d.Id == "gcore"))) parts.Add($"core +{pr["gcore"]:0}");
        if (IsSupported("gmem") && pr["gmem"] > BaseVal(TweakCatalog.All.First(d => d.Id == "gmem"))) parts.Add($"mem +{pr["gmem"]:0}");
        if (IsSupported("gpow") && pr["gpow"] > 100) parts.Add($"PL {pr["gpow"]:0}%");
        return string.Join(" · ", parts);
    }
}
