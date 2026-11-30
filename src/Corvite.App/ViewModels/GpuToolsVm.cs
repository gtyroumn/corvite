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
public sealed partial class GpuToolsVm : ObservableObject
{
    private readonly MainViewModel _m;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CancellationTokenSource? _cts;
    private GpuStatus? _st;

    public GpuToolsVm(MainViewModel m)
    {
        _m = m;
        _timer.Tick += async (_, _) => { _st = await Task.Run(NvGpu.Status); OnPropertyChanged(string.Empty); };
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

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
        _cts = new CancellationTokenSource();
        var scanner = new OcScanner { CeilingMhz = Ceiling() };
        var progress = new Progress<ScanProgress>(p =>
        {
            ScanProgress = (p.Step - 1 + (double)p.LoadedSeconds / p.HoldSeconds) / p.Steps;
            ScanText = string.Format(Loc.I["gt.sc.step"], p.OffsetMhz, p.LoadedSeconds, p.HoldSeconds)
                       + (p.Note == "low-load" ? " · " + Loc.I["gt.sc.lowload"] : "");
        });
        try
        {
            var r = await Task.Run(() => scanner.RunAsync(() => _m.CurrentGameName != null, progress, _cts.Token));
            ScanText = Loc.I["gt.sc.stop." + r.Stop];
            if (r.Stop is not (ScanStop.Unsupported or ScanStop.Cancelled) && r.Recommended > r.StartOffset) Recommended = r.Recommended;
        }
        catch (Exception ex) { ScanText = Loc.I["toast.fail"] + ex.Message; }
        finally { Scanning = false; _cts = null; Notify(); }
    }

    [RelayCommand] private void CancelScan() => _cts?.Cancel();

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
