using System.Media;
using System.Windows;
using System.Windows.Media;
using Corvite.App.Localization;
using Corvite.App.Theming;
using Corvite.Tweaks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Corvite.App.ViewModels;

public sealed record DurationItem(int Id) { public string Label => Id + " s"; public override string ToString() => Label; }

public sealed record BenchRowVm(string Metric, string A, string B, string Delta, Brush DeltaBrush);

/// <summary>
/// Measured before / after comparison (PresentMon). Flow: capture A with the current settings, apply changes, capture B in the same
/// scene, then keep the changes or undo them. The verdict compares the gain with the run's own noise, so a 1 % "gain" that is
/// within normal variation is called what it is.
/// </summary>
public sealed partial class BenchmarkPage : PageVm
{
    private readonly MainViewModel _m;
    private CancellationTokenSource? _cts;

    public BenchmarkPage(MainViewModel m) { _m = m; }

    public MainViewModel Main => _m;
    public string Title => Loc.I["n_bench"];
    public string Description => Loc.I["d_bench"];

    [ObservableProperty] private string _game = "";
    [ObservableProperty] private int _seconds = 60;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private BenchResult? _runA;
    [ObservableProperty] private BenchResult? _runB;

    public List<DurationItem> Durations { get; } = new() { new(30), new(60), new(90) };
    public bool ToolMissing => Benchmark.FindPresentMon() == null;
    public bool ToolReady => !ToolMissing;
    public bool CanCapture => ToolReady && !Running && Game.Trim().Length > 0;
    public bool CanCaptureB => CanCapture && RunA != null;
    public bool HasA => RunA != null;
    public bool HasBoth => RunA != null && RunB != null;
    public bool NotRunning => !Running;

    partial void OnGameChanged(string value) => Notify();
    partial void OnRunningChanged(bool value) => Notify();
    partial void OnRunAChanged(BenchResult? value) => Notify();
    partial void OnRunBChanged(BenchResult? value) => Notify();

    private void Notify()
    {
        OnPropertyChanged(nameof(CanCapture)); OnPropertyChanged(nameof(CanCaptureB)); OnPropertyChanged(nameof(HasA)); OnPropertyChanged(nameof(HasBoth));
        OnPropertyChanged(nameof(NotRunning)); OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(Verdict));
        OnPropertyChanged(nameof(VerdictBrush)); OnPropertyChanged(nameof(LineA)); OnPropertyChanged(nameof(LineB));
        OnPropertyChanged(nameof(ChartMax)); OnPropertyChanged(nameof(ChartMin)); OnPropertyChanged(nameof(Budget));
        foreach (var n in new[] { nameof(StageA), nameof(StageApply), nameof(StageB), nameof(StageDecide), nameof(StageAText), nameof(StageBText) }) OnPropertyChanged(n);
        _m.NotifyMeasured();
    }

    public override void Refresh()
    {
        if (Game.Length == 0 && _m.CurrentGameName is { } g) Game = g;
        base.Refresh();
    }

    [RelayCommand] private void UseDetected() { if (_m.CurrentGameName is { } g) Game = g; else Status = Loc.I["bn.nogame"]; }
    // ---------------------------------------------------------------- stages: 1 capture A · 2 apply · 3 capture B · 4 decide
    private int _histAtA = -1;
    public bool StageA => RunA != null;
    public bool StageApply => RunA != null && _m.HistDepth > _histAtA;
    public bool StageB => RunB != null;
    public bool StageDecide => RunA != null && RunB != null;
    public string StageAText => RunA == null ? Loc.I["bn.st.a0"] : string.Format(Loc.I["bn.st.a1"], RunA.Seconds, RunA.AvgFps);
    public string StageBText => RunB == null ? Loc.I["bn.st.b0"] : string.Format(Loc.I["bn.st.a1"], RunB.Seconds, RunB.AvgFps);

    /// <summary>"Apply &amp; benchmark": capture A, apply the pending changes, capture B, all while the game keeps running.</summary>
    public async Task RunWithApply(Func<Task> apply)
    {
        if (Running || ToolMissing) return;
        if (_m.CurrentGameName is { } g) Game = g;
        await Capture(true);
        if (RunA == null) return;
        Status = Loc.I["bn.applying"];
        await apply();
        await Capture(false);
    }

    [RelayCommand] private Task CaptureA() => Capture(true);
    [RelayCommand] private Task CaptureB() => Capture(false);
    [RelayCommand] private void Cancel() => _cts?.Cancel();
    [RelayCommand] private void Clear() { RunA = null; RunB = null; Status = ""; }
    [RelayCommand] private void Keep() { RunA = RunB; RunB = null; _histAtA = _m.HistDepth; Status = Loc.I["bn.kept"]; }
    [RelayCommand] private async Task RollBack() { await _m.UndoLastForBench(); RunB = null; Status = Loc.I["bn.rolled"]; }

    private async Task Capture(bool a)
    {
        if (!CanCapture) return;
        Running = true;
        _cts = new CancellationTokenSource();
        try
        {
            for (var i = 10; i > 0; i--)   // time to switch back to the game
            {
                Status = string.Format(Loc.I["bn.countdown"], i);
                await Task.Delay(1000, _cts.Token);
            }
            SystemSounds.Asterisk.Play();
            var started = DateTime.Now;
            var capture = Benchmark.CaptureAsync(Game.Trim(), Seconds, _cts.Token);
            while (!capture.IsCompleted)
            {
                var left = Math.Max(0, Seconds - (int)(DateTime.Now - started).TotalSeconds);
                Status = string.Format(Loc.I["bn.capturing"], left);
                await Task.WhenAny(capture, Task.Delay(1000));
            }
            var r = await capture;
            SystemSounds.Asterisk.Play();
            if (a) { RunA = r; RunB = null; _histAtA = _m.HistDepth; Status = Loc.I["bn.a_done"]; }
            else { RunB = r; Status = Loc.I["bn.b_done"]; }
        }
        catch (OperationCanceledException) { Status = Loc.I["bn.cancelled"]; }
        catch (Exception ex) { Status = Loc.I["bn.fail"] + ex.Message; Log.Info("benchmark failed: " + ex.Message); }
        finally { Running = false; _cts = null; }
    }

    // ---------------------------------------------------------------- results
    private static string F(double v) => v.ToString("0");
    private static string Pct(double a, double b) => a <= 0 ? "" : ((b - a) / a * 100).ToString("+0.0;−0.0;0") + "%";

    public List<BenchRowVm> Rows
    {
        get
        {
            var l = new List<BenchRowVm>();
            if (RunA == null) return l;
            var a = RunA; var b = RunB;
            Brush Up(double d) => d > 0.5 ? Palette.Ok : d < -0.5 ? Palette.Stop : Palette.Dim;
            void Row(string key, double va, double? vb, string fa, string? fb, bool lowerBetter = false)
            {
                var d = vb is double x && va > 0 ? (x - va) / va * 100 * (lowerBetter ? -1 : 1) : 0;
                l.Add(new BenchRowVm(Loc.I[key], fa, fb ?? "—", vb is double y ? Pct(va, y) : "", Up(d)));
            }
            Row("bn.avg", a.AvgFps, b?.AvgFps, F(a.AvgFps), b == null ? null : F(b.AvgFps));
            Row("bn.low1", a.Low1Fps, b?.Low1Fps, F(a.Low1Fps), b == null ? null : F(b.Low1Fps));
            Row("bn.low01", a.Low01Fps, b?.Low01Fps, F(a.Low01Fps), b == null ? null : F(b.Low01Fps));
            Row("bn.p99", a.P99Ms, b?.P99Ms, a.P99Ms.ToString("0.0") + " ms", b == null ? null : b.P99Ms.ToString("0.0") + " ms", lowerBetter: true);
            if (a.GpuBusyPct is double ga)
                l.Add(new BenchRowVm(Loc.I["bn.gpubusy"], ga.ToString("0") + "%", b?.GpuBusyPct is double gb ? gb.ToString("0") + "%" : "—",
                    Loc.I[ga >= 90 ? "bn.gpubound" : "bn.cpubound"], Palette.Dim));
            l.Add(new BenchRowVm(Loc.I["bn.noise"], "±" + Noise(a).ToString("0.0") + "%", b == null ? "—" : "±" + Noise(b).ToString("0.0") + "%", "", Palette.Dim));
            return l;
        }
    }

    /// <summary>Run-to-run noise estimate: spread of the average FPS of 5-second blocks inside one run.</summary>
    private static double Noise(BenchResult r)
    {
        var blocks = new List<double>();
        double t = 0; var frames = new List<double>();
        foreach (var ft in r.FrameTimes)
        {
            frames.Add(ft); t += ft;
            if (t >= 5000) { blocks.Add(1000 / frames.Average()); frames.Clear(); t = 0; }
        }
        if (blocks.Count < 3) return 2;
        var m = blocks.Average();
        var sd = Math.Sqrt(blocks.Sum(x => (x - m) * (x - m)) / (blocks.Count - 1));
        return sd / m * 100 / Math.Sqrt(blocks.Count);   // standard error of the run mean, in percent
    }

    public string Verdict
    {
        get
        {
            if (RunA == null || RunB == null) return "";
            var gain = (RunB.AvgFps - RunA.AvgFps) / RunA.AvgFps * 100;
            var low = (RunB.Low1Fps - RunA.Low1Fps) / RunA.Low1Fps * 100;
            var noise = Math.Max(1.0, 2 * Math.Max(Noise(RunA), Noise(RunB)));
            if (gain > noise || low > noise * 2) return string.Format(Loc.I["bn.v.better"], gain.ToString("+0.0;−0.0"), low.ToString("+0.0;−0.0"));
            if (gain < -noise || low < -noise * 2) return string.Format(Loc.I["bn.v.worse"], gain.ToString("+0.0;−0.0"));
            return string.Format(Loc.I["bn.v.same"], noise.ToString("0.0"));
        }
    }

    public Brush VerdictBrush => Verdict.Length == 0 ? Palette.Dim
        : RunB!.AvgFps >= RunA!.AvgFps ? Palette.Ok : Palette.Warn;

    // ---------------------------------------------------------------- chart (frame time over the run; 600 × 160 units)
    /// <summary>Top of the chart: the slowest frame, but at most 4 × the median so a single hitch does not flatten everything.</summary>
    public double ChartMax => Range().Max;
    /// <summary>Bottom of the chart: a bit under the fastest frames, so the lines use the whole height.</summary>
    public double ChartMin => Range().Min;

    private (double Min, double Max) Range()
    {
        var all = (RunA?.FrameTimes ?? Array.Empty<double>()).Concat(RunB?.FrameTimes ?? Array.Empty<double>()).OrderBy(x => x).ToList();
        if (all.Count == 0) return (0, 20);
        var med = all[all.Count / 2];
        var max = Math.Min(all[^1], med * 4) * 1.05;
        var min = Math.Max(0, all[(int)(all.Count * 0.002)] * 0.85);
        return (Math.Floor(min), Math.Ceiling(Math.Max(max, min + 2)));
    }

    private static double Y(double ms, (double Min, double Max) r) => 160 - Math.Clamp((ms - r.Min) / (r.Max - r.Min), 0, 1) * 160;

    public PointCollection LineA => Line(RunA);
    public PointCollection LineB => Line(RunB);

    /// <summary>Dashed line of the frame budget of the faster run's average (what "smooth" looks like for this game).</summary>
    public double Budget => RunA == null ? -10 : Y(1000 / Math.Max(RunA.AvgFps, RunB?.AvgFps ?? 0), Range());

    private PointCollection Line(BenchResult? r)
    {
        var pts = new PointCollection();
        if (r == null || r.FrameTimes.Count == 0) return pts;
        var range = Range();
        const int buckets = 300;
        var per = Math.Max(1, r.FrameTimes.Count / buckets);
        for (int i = 0, k = 0; i < r.FrameTimes.Count; i += per, k++)
        {
            // the worst frame of each bucket: spikes stay visible after downsampling
            var w = 0.0;
            for (var j = i; j < Math.Min(i + per, r.FrameTimes.Count); j++) w = Math.Max(w, r.FrameTimes[j]);
            var x = (double)i / Math.Max(1, r.FrameTimes.Count - 1) * 600;
            pts.Add(new Point(x, Y(w, range)));
        }
        return pts;
    }
}
