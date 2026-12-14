using System.Security.Cryptography;
using System.Text.Json;
using ComixRecomp.Core;

namespace ComixRecomp.Recompiler;

public sealed class RecompManifest
{
    public string RomSha1 { get; set; } = "";
    public int RecompilerVersion { get; set; }
    public int Functions { get; set; }
    public int Blocks { get; set; }
    public int Instructions { get; set; }
    public DateTime CreatedUtc { get; set; }
    public long ElapsedMs { get; set; }
}

internal static class RecompCache
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static bool IsValid(byte[] rom, int version)
    {
        if (!File.Exists(AppPaths.RecompAssemblyPath) || !File.Exists(AppPaths.RecompManifestPath))
            return false;
        var m = ReadManifest();
        if (m == null || m.RecompilerVersion != version) return false;
        string sha1 = Convert.ToHexString(SHA1.HashData(rom));
        return string.Equals(m.RomSha1, sha1, StringComparison.OrdinalIgnoreCase);
    }

    public static RecompManifest? ReadManifest()
    {
        try
        {
            if (!File.Exists(AppPaths.RecompManifestPath)) return null;
            return JsonSerializer.Deserialize<RecompManifest>(File.ReadAllText(AppPaths.RecompManifestPath), JsonOpts);
        }
        catch { return null; }
    }

    public static void WriteManifest(RecompManifest manifest)
    {
        AppPaths.EnsureAll();
        File.WriteAllText(AppPaths.RecompManifestPath, JsonSerializer.Serialize(manifest, JsonOpts));
    }
}
