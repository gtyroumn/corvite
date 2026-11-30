using Corvite.App.Localization;
using Corvite.Core.Catalog;
using Corvite.Core.Hardware;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Corvite.App.ViewModels;

/// <summary>Processor page header cards: the thermal guard limits for this CPU and, on dual-CCD X3D, why two settings are locked.</summary>
public sealed class CpuGuardVm : ObservableObject
{
    private readonly MainViewModel _m;
    public CpuGuardVm(MainViewModel m) { _m = m; }

    private int? Tj => CpuTraits.Tjmax(_m.Info.CpuName, _m.Platform == PlatformKind.Laptop);
    public string CpuLimit => $"{_m.CpuLimit:0} °C" + (Tj is int j ? $"  (Tjmax {j} − 3)" : "");
    public string GpuLimit => $"{_m.GpuLimit:0} °C";
    public string HotLimit => $"{MainViewModel.GpuHotspotLimit:0} °C";
    public bool IsX3d => CpuTraits.IsDualCcdX3d(_m.Info.CpuName);
    public string X3dText => Loc.I["ai.h.x3d"];
    public void Refresh() => OnPropertyChanged(string.Empty);
}
