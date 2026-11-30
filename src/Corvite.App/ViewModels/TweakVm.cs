using System.Windows.Media;
using Corvite.App.Localization;
using Corvite.App.Theming;
using Corvite.Core.Catalog;
using Corvite.Core.Engine;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Corvite.App.ViewModels;

/// <summary>One row (toggle or slider). State lives in MainViewModel; this class only presents it.</summary>
public sealed class TweakVm : ObservableObject
{
    private readonly MainViewModel _o;
    public TweakDef Def { get; }

    public TweakVm(TweakDef def, MainViewModel owner) { Def = def; _o = owner; }

    public bool IsToggle => Def.IsToggle;
    public bool IsSlider => !Def.IsToggle;
    public bool IsGuard => Def.IsGuard;

    private string K(string f) => $"tw.{Def.Id}.{f}";
    public string Title => Loc.I[K("name")];
    public string Sub => Loc.I[K("sub")];
    public string Desc => Loc.I[K("desc")];

    public double Value
    {
        get => _o.GetValue(Def.Id);
        set { if (Math.Abs(value - _o.GetValue(Def.Id)) > 1e-9) _o.SetValue(Def.Id, value); }
    }

    public bool IsOn { get => Value >= 0.5; set => Value = value ? 1 : 0; }

    public double Minimum => Def.Min;
    public double Maximum => ProfileEngine.EffectiveMax(Def, _o.Platform);
    public double Step => Def.Step;

    public bool IsChanged => Math.Abs(_o.GetValue(Def.Id) - _o.GetApplied(Def.Id)) > 1e-9;

    /// <summary>Slider position 0..1 (drives the dimmed part of the track).</summary>
    public double Position => IsSlider ? ProfileEngine.PositionOf(Def, Value, _o.Platform) : 0;
    public int Zone => IsSlider ? ProfileEngine.ZoneOfValue(Def, Value, _o.Platform) : Def.Risk;

    public Brush ZoneBrush => Palette.Risk(Zone);

    /// <summary>False for tweaks without a real implementation (or not applicable to this PC): the row is shown locked.</summary>
    public bool IsEnabled => _o.IsSupported(Def.Id);
    public bool IsLocked => !IsEnabled;

    /// <summary>Clicking the grey "locked" chip explains why and where to get the official program.</summary>
    public ICommand InfoCommand => new RelayCommand(() => { if (!IsEnabled) _o.ShowToolInfo(Def.Id); });
    public System.Windows.Input.Cursor ChipCursor => IsEnabled ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand;

    public string ChipText => !IsEnabled ? Loc.I[_o.LockKey(Def.Id)]
        : Def.IsGuard ? Loc.I["risk.guard"] : Loc.I[$"risk.{Def.Risk}"];
    public Brush ChipBrush => !IsEnabled ? Palette.Dim
        : Def.IsGuard ? Palette.AccentLight : Palette.Risk(Def.Risk);

    public string ValueText => IsSlider ? FormatValue(Value) : "";

    /// <summary>A slider value as the user sees it ("+120 MHz", "High"); also used by the change preview.</summary>
    public string FormatValue(double value)
    {
        var v = (int)Math.Round(value);
        if (Def.LabelCount > 0) return Loc.I[K($"lbl{Math.Clamp(v, 0, Def.LabelCount - 1)}")];
        var unit = Def.UnitKey is null ? "" : Loc.I[Def.UnitKey];
        var u = unit == "%" ? "%" : " " + unit;
        return (Def.ShowPlus && v > 0 ? "+" : "") + v + u;
    }

    // ---- named levels (priority, boost mode) are shown as a segmented control instead of a slider
    public bool HasSegments => IsSlider && Def.LabelCount > 0 && !Def.IsGuard;
    public bool HasTrack => IsSlider && !HasSegments;
    public List<SegmentVm> Segments => !HasSegments ? new() : Enumerable.Range(0, Def.LabelCount)
        .Select(i => new SegmentVm(Loc.I[K($"lbl{i}")], Math.Abs(Value - i) < 0.5, new RelayCommand(() => { if (IsEnabled) Value = i; })))
        .ToList();

    public string LevelWord => !IsSlider || Def.IsGuard ? ""
        : !ProfileEngine.IsActive(Def, Value) ? Loc.I["risk.std"] : Loc.I[$"risk.{Zone}"];

    public Brush LevelBrush => !ProfileEngine.IsActive(Def, Value) ? Palette.Dim : Palette.Risk(Zone);

    // ---- tooltip (TZ section 6)
    public string TipFps
    {
        get
        {
            if (Def.FpsMax == 0) return Loc.I["tip.nofps"];
            if (Def.IsToggle) return $"~+{Def.FpsMin}–{Def.FpsMax}%";
            var pre = Loc.I.Lang switch { "en" => "up to ~+", _ => "до ~+" };
            return $"{pre}{Def.FpsMax}% {Loc.I["tip.atmax"]}";
        }
    }
    public string TipStab => Loc.I[K("stab")];
    public string TipLat => Loc.I[K("lat")];
    public string TipTemp => Loc.I[K("temp")];
    public bool TipShowToggleChip => IsToggle;
    public bool TipShowSliderWarn => IsSlider && !Def.IsGuard;
    public string TipSliderWarn => Loc.I["tip.sliderwarn"];
    public bool HasNote => Def.HasNote;
    public string Note => Def.HasNote ? Loc.I[K("note")] : "";
    public string TipFoot => Loc.I["tip.foot"];

    public void Refresh() => OnPropertyChanged(string.Empty);
}

public sealed record SegmentVm(string Label, bool IsOn, ICommand Command);

public sealed class GroupVm : ObservableObject
{
    private readonly string _key;
    public GroupVm(string key, List<TweakVm> items) { _key = key; Items = items; }
    public string Title => Loc.I[_key];
    public List<TweakVm> Items { get; }
    public void Refresh() => OnPropertyChanged(string.Empty);
}
