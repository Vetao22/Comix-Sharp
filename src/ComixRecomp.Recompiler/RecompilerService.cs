namespace ComixRecomp.Recompiler;

public sealed record RecompProgress(string Stage, double Fraction, string Detail);

public sealed record RecompResult(
    bool Success,
    string Message,
    int Functions,
    int Blocks,
    int Instructions,
    TimeSpan Elapsed,
    string OutputPath);

/// <summary>
/// Public entry point used by the launcher. Translates the 68000 program of the ROM into C#,
/// compiles it with Roslyn, initializes the artist Texture Pack folder tree, and caches results in data/.
/// </summary>
public sealed partial class RecompilerService
{
    /// <summary>Bump whenever generated code semantics change so caches get rebuilt.</summary>
    public const int RecompilerVersion = 4;

    /// <summary>True when a cached recompiled assembly exists for this ROM (never blocked by texture packs).</summary>
    public static bool IsUpToDate(byte[] rom)
        => RecompCache.IsValid(rom, RecompilerVersion);

    public Task<RecompResult> RecompileAsync(
        byte[] rom,
        IProgress<RecompProgress>? progress,
        CancellationToken ct = default,
        bool forceFullRecompile = false)
        => Task.Run(() => Recompile(rom, progress, ct, forceFullRecompile), ct);

    public Task<int> RefreshTexturePackAsync(
        byte[] rom,
        IProgress<RecompProgress>? progress = null,
        CancellationToken ct = default)
        => Task.Run(() => TexturePackInitializer.ExportInitialPack(rom, null, progress, ct).Manifest.Entries.Count, ct);
}
