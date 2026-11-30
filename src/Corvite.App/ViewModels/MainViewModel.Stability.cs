using System.Windows;
using Corvite.App.Localization;
using Corvite.Core.Catalog;
using Corvite.Core.Hardware;
using Corvite.Hardware;
using Corvite.Tweaks;

namespace Corvite.App.ViewModels;

/// <summary>
/// Stability watchdog. Two signals roll back changes that push the hardware:
/// 1. temperature: CPU above its own limit (Tjmax − 3 from the processor list), GPU core above the guard threshold, or GPU hot spot
///    above 105 °C, three samples in a row;
/// 2. Windows events: a graphics driver reset (Display 4101) or an NVIDIA driver error after a GPU overclock.
/// Only the "pushing" changes are undone (GPU power / offsets / clock cap, CPU boost mode, energy preference, minimum state), the
/// newest first. Windows settings such as Game Mode or DVR have nothing to do with heat and are left alone.
/// </summary>
public partial class MainViewModel
{
    private static readonly HashSet<string> PushIds = new() { "gpow", "gcore", "gmem", "gcap", "bmode", "epp", "minst" };
    private static readonly HashSet<string> GpuOcIds = new() { "gpow", "gcore", "gmem", "gcap" };
    private const string OcSinceKey = "oc.since";

    private int _hotTicks;
    private DateTime _lastEventCheck = DateTime.MinValue;
    private DateTime _ocSince = DateTime.MinValue;
    private string? _unstableText;

    /// <summary>CPU rollback limit: 3 °C under the processor's own maximum, so a Ryzen 7000 at 95 °C or a Core i9 at 100 °C is not "hot".</summary>
    public double CpuLimit => (CpuTraits.Tjmax(Info.CpuName, Platform == PlatformKind.Laptop) is int j ? j : 100) - 3;
    public double GpuLimit => _s["g_temp"];
    public const double GpuHotspotLimit = 105;

    /// <summary>One line under the protection settings: the limits that apply to this machine.</summary>
    public string WatchdogText => string.Format(Loc.I["wd.limits"], Math.Round(CpuLimit), Math.Round(GpuLimit), GpuHotspotLimit);

    private bool HasPushChanges => _hist.Any(h => h.Ids.Any(PushIds.Contains));

    /// <summary>Called for every sensor sample.</summary>
    private void Watchdog(SensorSample s)
    {
        if (IsBusy || _s["g_roll"] < 0.5 || !HasPushChanges) { _hotTicks = 0; return; }

        var cpuHot = s.CpuTemp is double c && !s.TempFromAcpi && c >= CpuLimit;
        var gpuHot = s.GpuTemp is double g && g >= GpuLimit || s.GpuHotspot is double h && h >= GpuHotspotLimit;
        _hotTicks = cpuHot || gpuHot ? _hotTicks + 1 : 0;
        if (_hotTicks >= 3)
        {
            _hotTicks = 0;
            var what = gpuHot ? $"GPU {s.GpuTemp:0}/{s.GpuHotspot:0} °C" : $"CPU {s.CpuTemp:0} °C";
            Log.Info($"watchdog: too hot ({what}), rolling back the newest pushing change");
            _ = RollbackPush(gpuHot && !cpuHot ? GpuOcIds : PushIds, Loc.I["toast.rollback"] + " · " + what);
            return;
        }

        // driver resets are checked every 20 s while a GPU overclock is applied
        if (_ocSince == DateTime.MinValue || DateTime.Now - _lastEventCheck < TimeSpan.FromSeconds(20)) return;
        _lastEventCheck = DateTime.Now;
        var since = _ocSince;
        _ = Task.Run(() => StabilityLog.Since(since)).ContinueWith(t =>
        {
            if (t.Result.Count == 0) return;
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (StabilityLog.HasGpuTrouble(t.Result) && _hist.Any(hh => hh.Ids.Any(GpuOcIds.Contains)))
                {
                    Log.Info("watchdog: graphics driver reset after the GPU overclock, rolling it back");
                    _ = RollbackPush(GpuOcIds, Loc.I["wd.tdr"], all: true);
                }
                else if (t.Result.Any(e => e.Kind == StabilityEvent.HardwareError))
                {
                    Toast(Loc.I["wd.whea"]);
                    _ocSince = DateTime.Now;   // tell once per event burst
                }
            });
        });
    }

    /// <summary>Undoes the given ids from the newest history entry that has any of them (or from all entries).</summary>
    private async Task RollbackPush(HashSet<string> ids, string toast, bool all = false)
    {
        if (IsBusy) return;
        IsBusy = true;
        var entries = _hist.ToList();   // newest first
        var restored = new List<string>();
        foreach (var h in entries)
        {
            var hit = h.Ids.Where(ids.Contains).ToList();
            if (hit.Count == 0) continue;
            var snaps = h.Snaps.Where(kv => hit.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            Dictionary<string, string> failed;
            try { failed = await Task.Run(() => _engine.Restore(snaps)); }
            catch (Exception ex) { failed = snaps.Keys.ToDictionary(k => k, _ => ex.Message); }
            foreach (var id in hit.Where(id => !failed.ContainsKey(id)))
            {
                if (h.Prior.TryGetValue(id, out var v)) SetBoth(id, v);
                h.Ids.Remove(id); h.Snaps.Remove(id); h.Prior.Remove(id);
                restored.Add(id);
            }
            if (!all) break;
        }
        // drop history entries that became empty
        var keep = _hist.Where(h => h.Ids.Count > 0).Reverse().ToList();
        _hist.Clear();
        foreach (var h in keep) _hist.Push(h);
        UpdateOcSince();
        _profile = DetectProfileLocal();
        IsBusy = false;
        if (restored.Count > 0) _lastRollback = DateTime.Now;
        if (restored.Count > 0) Toast(toast + " · " + string.Join(", ", restored.Where(_vms.ContainsKey).Select(i => _vms[i].Title)));
    }

    /// <summary>Remembers when a GPU overclock went live (survives restarts), so a crash afterwards can be linked to it.</summary>
    private void UpdateOcSince()
    {
        var gpuOc = GpuOcIds.Any(id => IsSupported(id) && Math.Abs(_a[id] - BaseVal(TweakCatalog.All.First(d => d.Id == id))) > 1e-9);
        if (!gpuOc) { _ocSince = DateTime.MinValue; StateStore.Remove(OcSinceKey); return; }
        if (_ocSince == DateTime.MinValue)
        {
            _ocSince = DateTime.Now;
            StateStore.Set(OcSinceKey, _ocSince.ToString("o"));
        }
    }

    /// <summary>
    /// At start-up: if a GPU overclock was live in the previous session and Windows then logged a crash, a driver reset or a hardware
    /// error, say so on the Overview. NVML offsets are gone after a reboot anyway, so nothing has to be undone.
    /// </summary>
    private async Task CheckLastSessionAsync()
    {
        if (!DateTime.TryParse(StateStore.Get(OcSinceKey), null, System.Globalization.DateTimeStyles.RoundtripKind, out var since)) return;
        var hits = await Task.Run(() => StabilityLog.Since(since));
        var bad = hits.Where(h => h.Kind != StabilityEvent.HardwareError || hits.Count(x => x.Kind == StabilityEvent.HardwareError) >= 3).ToList();
        StateStore.Remove(OcSinceKey);
        if (bad.Count == 0) return;
        var first = bad.OrderBy(h => h.When).First();
        _unstableText = string.Format(Loc.I["wd.last"], first.When.ToString("dd.MM HH:mm"), Loc.I["wd.ev." + first.Kind]);
        Log.Info($"last session: {bad.Count} stability events since {since:o}");
        if (CurrentPage is OverviewPage) Navigate(Section.Overview);
    }
}
