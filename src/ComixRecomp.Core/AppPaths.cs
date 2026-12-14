namespace ComixRecomp.Core;

/// <summary>Central place for every on-disk location used by the app. Everything lives next to the executable.</summary>
public static class AppPaths
{
    private static string? _customDataDir;

    public static string BaseDir { get; set; } = AppContext.BaseDirectory;

    public static void SetDataDir(string? path)
    {
        _customDataDir = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }

    public static string DataDir =>
        !string.IsNullOrWhiteSpace(_customDataDir)
            ? _customDataDir
            : (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RECOMPLAUNCHER_DATA"))
                ? Path.GetFullPath(Environment.GetEnvironmentVariable("RECOMPLAUNCHER_DATA")!)
                : Path.Combine(BaseDir, "data"));
    public static string RomDir => Path.Combine(DataDir, "rom");
    public static string RomPath => Path.Combine(RomDir, "comixzone.bin");
    public static string RecompDir => Path.Combine(DataDir, "recomp");
    public static string RecompAssemblyPath => Path.Combine(RecompDir, "ComixZone.Recompiled.dll");
    public static string RecompManifestPath => Path.Combine(RecompDir, "manifest.json");
    public static string RecompSourceDir => Path.Combine(RecompDir, "src");
    public static string SaveStateDir => Path.Combine(DataDir, "savestates");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string RemasterDir => Path.Combine(DataDir, "remaster");
    public static string LogDir => Path.Combine(DataDir, "logs");

    public static void EnsureAll()
    {
        foreach (var d in new[] { DataDir, RomDir, RecompDir, SaveStateDir, RemasterDir, LogDir })
            Directory.CreateDirectory(d);
    }
}
