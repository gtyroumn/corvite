using System.IO;
using Corvite.App.Localization;
using Corvite.Core.Catalog;
using Corvite.Tweaks;

namespace Corvite.App.ViewModels;

/// <summary>Benchmark page and NVIDIA GPU tools: long-lived view models (a capture or a scan keeps running while you switch pages).</summary>
public partial class MainViewModel
{
    private BenchmarkPage? _bench;
    private GpuToolsVm? _gpuTools;

    public BenchmarkPage Bench => _bench ??= new BenchmarkPage(this);

    /// <summary>The NVIDIA tools card, only for NVIDIA cards with the driver library present.</summary>
    private GpuToolsVm? GpuTools => Info.GpuBrand == GpuVendor.Nvidia && Corvite.Tweaks.Tweaks.NvGpu.Present ? _gpuTools ??= new GpuToolsVm(this) : null;

    /// <summary>Process name of the game the game session detected, or null.</summary>
    public string? CurrentGameName => _game?.CurrentGame;

    public Task UndoLastForBench() => UndoSteps(1, Loc.I["undo_t"]);

    /// <summary>The release build carries PresentMon (MIT) as an embedded resource; it is unpacked once to %ProgramData%\Corvite\Tools.</summary>
    private static void UnpackPresentMon()
    {
        try
        {
            var asm = typeof(MainViewModel).Assembly;
            var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.StartsWith("PresentMon", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (name == null) return;
            AppPaths.Ensure(Benchmark.ToolDir);
            var target = Path.Combine(Benchmark.ToolDir, name);
            using var s = asm.GetManifestResourceStream(name);
            if (s == null || (File.Exists(target) && new FileInfo(target).Length == s.Length)) return;
            using var f = File.Create(target);
            s.CopyTo(f);
            foreach (var lic in asm.GetManifestResourceNames().Where(n => n.StartsWith("PresentMon-LICENSE", StringComparison.OrdinalIgnoreCase)))
            {
                using var ls = asm.GetManifestResourceStream(lic);
                using var lf = File.Create(Path.Combine(Benchmark.ToolDir, lic));
                ls?.CopyTo(lf);
            }
            Log.Info("PresentMon unpacked: " + target);
        }
        catch (Exception ex) { Log.Info("PresentMon unpack: " + ex.Message); }
    }
}
