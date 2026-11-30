using System.Windows.Media;
using System.Windows.Threading;
using Corvite.App.Localization;
using Corvite.App.Theming;
using Corvite.Core.Catalog;
using Corvite.Core.Hardware;
using Corvite.Tweaks;
using Corvite.Tweaks.Tweaks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Corvite.App.ViewModels;

/// <summary>
/// NVIDIA card on the Graphics page: what holds the clock back right now (power, temperature, voltage) and the core clock scanner.
/// The scanner only finds a value; it is put on the core offset slider and applied with the normal Apply, so Undo works.
/// </summary>
/// <summary>State 0 running, 1 passed, 2 failed.</summary>
public sealed record ScanStepVm(int Offset, int State)
{
    public string Label => "+" + Offset;
    public System.Windows.Media.Brush Fill => State switch { 1 => Palette.Ok, 2 => Palette.Stop, _ => Palette.AccentLight };
    public double BarHeight => State == 0 ? 36 : 48;
}

public sealed partial class GpuToolsVm : ObservableObject
{
    private readonly MainViewModel _m;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CancellationTokenSource? _cts;
    private GpuStatus? _st;

    public GpuToolsVm(MainViewModel m)
    {
        _m = m;
        _timer.Tick += async (_, _) =>
        {
            _st = await Task.Run(NvGpu.Status);
            // the limit history only counts samples under load: an idle card is "limited" by nothing useful
            if (_st.Load is uint l && l >= 50)
            {
                _hist.Enqueue(_st.Limit);
                while (_hist.Count > 150) _hist.Dequeue();   // last ~5 minutes of load
            }
            OnPropertyChanged(string.Empty);
        };
        _timer.Start();   // cheap NVML reads; the Overview shows the history too
    }

    public void Start() => _timer.Start();
    public void Stop() { }   // kept running: the Overview bar needs the history

    // ---------------------------------------------------------------- limit history (Overview bar)
    private readonly Queue<GpuLimit> _hist = new();
    private double Share(params GpuLimit[] l) => _hist.Count == 0 ? 0 : _hist.Count(l.Contains) / (double)_hist.Count;
    public bool HasHistory => _hist.Count >= 5;
    public bool NoHistory => !HasHistory;
    public System.Windows.GridLength PowerCol => new(Math.Max(Share(GpuLimit.Power), 0.0001), System.Windows.GridUnitType.Star);
    public System.Windows.GridLength ThermalCol => new(Math.Max(Share(GpuLimit.Thermal), 0.0001), System.Windows.GridUnitType.Star);
    public System.Windows.GridLength VoltageCol => new(Math.Max(Share(GpuLimit.Voltage), 0.0001), System.Windows.GridUnitType.Star);
    public System.Windows.GridLength OtherCol => new(Math.Max(Share(GpuLimit.Other, GpuLimit.Unknown, GpuLimit.Idle), 0.0001), System.Windows.GridUnitType.Star);
    public string PowerShare => $"{Loc.I["gt.lim.Power"]} {Share(GpuLimit.Power):P0}";
    public string ThermalShare => $"{Loc.I["gt.lim.Thermal"]} {Share(GpuLimit.Thermal):P0}";
    public string VoltageShare => $"{Loc.I["gt.lim.Voltage"]} {Share(GpuLimit.Voltage):P0}";
    /// <summary>Advice for the most common limit under load.</summary>
    public string HistoryHint
    {
        get
        {
            if (!HasHistory) return Loc.I["gt.hint.Idle"];
            var top = new[] { GpuLimit.Power, GpuLimit.Thermal, GpuLimit.Voltage }.OrderByDescending(l => Share(l)).First();
            return Loc.I["gt.hint." + top];
        }
    }

    // ---------------------------------------------------------------- live limit reason
    public bool HasStatus => _st != null;
    public string ClockText => _st?.ClockMhz is uint c ? $"{c} / {_st.MaxClockMhz?.ToString() ?? "—"} {Loc.I["mhz"]}" : "—";
    public string LoadText => _st?.Load is uint l ? l + "%" : "—";
    public string TempText => _st?.TempC is uint t ? t + " °C" : "—";
    public string PowerText => _st?.PowerW is double p ? $"{p:0} / {_st.PowerLimitW:0} W" : "—";
    public string LimitText => Loc.I["gt.lim." + (_st?.Limit ?? GpuLimit.Unknown)];
    public string LimitHint => Loc.I["gt.hint." + (_st?.Limit ?? GpuLimit.Unknown)];
    public Brush LimitBrush => (_st?.Limit ?? GpuLimit.Unknown) switch
    {
        GpuLimit.Thermal => Palette.Hot,
        GpuLimit.Power => Palette.Warn,
        GpuLimit.Voltage => Palette.Ok,
        _ => Palette.Dim
    };

    // ---------------------------------------------------------------- scanner
    [ObservableProperty] private bool _scanning;
    [ObservableProperty] private double _scanProgress;
    [ObservableProperty] private string _scanText = "";
    [ObservableProperty] private int? _recommended;

    /// <summary>One bar per tested offset: passed, running or failed.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ScanStepVm> Steps { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<string> Log { get; } = new();
    public bool HasSteps => Steps.Count > 0;

    public bool NotScanning => !Scanning;
    public bool HasResult => Recommended != null && !Scanning;
    public string ResultText => Recommended is int r ? string.Format(Loc.I["gt.sc.result"], r) : "";
    public bool CanScan => !Scanning && NvGpu.CoreOffset() != null;

    /// <summary>Highest offset the scanner tries: the card's "Maximum" reference value + 30 MHz; unknown or laptop cards stop lower.</summary>
    private int Ceiling()
    {
        var laptop = _m.Platform == PlatformKind.Laptop || _m.Info.GpuName.Contains("Laptop", StringComparison.OrdinalIgnoreCase);
        var g = laptop ? null : GpuDb.Detect(_m.Info.GpuName);
        return g is { IsNvidia: true } ? GpuGuide.NvidiaSteps(g).Core[2] + 30 : laptop ? 90 : 120;
    }

    [RelayCommand]
    private async Task Scan()
    {
        if (!CanScan) return;
        var game = _m.CurrentGameName;
        if (game == null) { ScanText = Loc.I["gt.sc.needgame"]; return; }
        Scanning = true; Recommended = null;
        Steps.Clear(); Log.Clear();
        _cts = new CancellationTokenSource();
        var scanner = new OcScanner { CeilingMhz = Ceiling() };
        var progress = new Progress<ScanProgress>(p =>
        {
            if (Steps.Count == 0 || Steps[^1].Offset != p.OffsetMhz)
            {
                if (Steps.Count > 0) { Steps[^1] = Steps[^1] with { State = 1 }; AddLog(Steps[^1].Offset, true); }
                Steps.Add(new ScanStepVm(p.OffsetMhz, 0));
                OnPropertyChanged(nameof(HasSteps));
            }
            ScanProgress = (p.Step - 1 + (double)p.LoadedSeconds / p.HoldSeconds) / p.Steps;
            ScanText = string.Format(Loc.I["gt.sc.step"], p.OffsetMhz, p.LoadedSeconds, p.HoldSeconds)
                       + (p.Note == "low-load" ? " · " + Loc.I["gt.sc.lowload"] : "");
        });
        try
        {
            var r = await Task.Run(() => scanner.RunAsync(() => _m.CurrentGameName != null, progress, _cts.Token));
            ScanText = Loc.I["gt.sc.stop." + r.Stop];
            if (Steps.Count > 0)
            {
                var failed = r.Stop == ScanStop.DriverTrouble;
                Steps[^1] = Steps[^1] with { State = failed ? 2 : r.LastGood >= Steps[^1].Offset ? 1 : 0 };
                if (failed || r.LastGood >= Steps[^1].Offset) AddLog(Steps[^1].Offset, !failed);
            }
            if (r.Stop is not (ScanStop.Unsupported or ScanStop.Cancelled) && r.Recommended > r.StartOffset) Recommended = r.Recommended;
        }
        catch (Exception ex) { ScanText = Loc.I["toast.fail"] + ex.Message; }
        finally { Scanning = false; _cts = null; Notify(); }
    }

    [RelayCommand] private void CancelScan() => _cts?.Cancel();

    private void AddLog(int offset, bool pass)
    {
        var s = _st;
        Log.Insert(0, $"+{offset} MHz · {s?.ClockMhz?.ToString() ?? "—"} MHz · {s?.PowerW?.ToString("0") ?? "—"} W · {s?.TempC?.ToString() ?? "—"} °C — "
                      + Loc.I[pass ? "gt.sc.pass" : "gt.sc.fail"]);
        while (Log.Count > 4) Log.RemoveAt(Log.Count - 1);
    }

    /// <summary>Puts the found offset on the core slider; the user applies it like any other change.</summary>
    [RelayCommand]
    private void UseResult()
    {
        if (Recommended is not int r) return;
        _m.SetValue("gcore", Math.Min(r, 200));
        ScanText = Loc.I["gt.sc.pending"];
        Recommended = null;
    }

    partial void OnScanningChanged(bool value) => Notify();
    partial void OnRecommendedChanged(int? value) => Notify();

    private void Notify()
    {
        OnPropertyChanged(nameof(NotScanning)); OnPropertyChanged(nameof(HasResult)); OnPropertyChanged(nameof(ResultText)); OnPropertyChanged(nameof(CanScan));
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}
