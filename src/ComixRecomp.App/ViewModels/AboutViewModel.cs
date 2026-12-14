using System.Text.Json;
using ComixRecomp.Core;
using ComixRecomp.Core.Rom;

namespace ComixRecomp.App.ViewModels;

public sealed class AboutViewModel : ViewModelBase
{
    private string _romTitle = "—";
    private string _romSerial = "—";
    private string _romSha1 = "—";
    private string _romRegion = "—";
    private string _recompStats = "Not recompiled yet.";
    private string _dataPath = AppPaths.DataDir;

    public string RomTitle { get => _romTitle; private set => SetField(ref _romTitle, value); }
    public string RomSerial { get => _romSerial; private set => SetField(ref _romSerial, value); }
    public string RomSha1 { get => _romSha1; private set => SetField(ref _romSha1, value); }
    public string RomRegion { get => _romRegion; private set => SetField(ref _romRegion, value); }
    public string RecompStats { get => _recompStats; private set => SetField(ref _recompStats, value); }
    public string DataPath { get => _dataPath; private set => SetField(ref _dataPath, value); }

    public string LegalNote =>
        "Comix Sharp — native PC recompilation runtime for Comix Zone © SEGA (1995). " +
        "This project does not include any ROMs or copyrighted assets; " +
        "you must provide your own legitimate copy of the ROM to build the native PC executable.";

    public override void OnNavigatedTo() => Refresh();

    public void Refresh()
    {
        DataPath = AppPaths.DataDir;
        var res = RomStore.CheckInternal();
        if (res.IsOk)
        {
            RomTitle = res.Title;
            RomSerial = res.Serial;
            RomSha1 = res.Sha1 ?? "—";
            RomRegion = res.Region;
        }
        if (File.Exists(AppPaths.RecompManifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.RecompManifestPath));
                var r = doc.RootElement;
                int v = r.TryGetProperty("recompilerVersion", out var vp) ? vp.GetInt32() : 1;
                int f = r.TryGetProperty("functions", out var fp) ? fp.GetInt32() : 0;
                int b = r.TryGetProperty("blocks", out var bp) ? bp.GetInt32() : 0;
                int ins = r.TryGetProperty("instructions", out var ip) ? ip.GetInt32() : 0;
                long ms = r.TryGetProperty("elapsedMs", out var mp) ? mp.GetInt64() : 0;
                RecompStats = $"Version {v} • {f:N0} functions • {b:N0} blocks • {ins:N0} instructions • {ms / 1000.0:F2}s";
            }
            catch { }
        }
    }
}
