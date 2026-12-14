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
/// compiles it with Roslyn and caches the resulting assembly in data/recomp.
/// </summary>
public sealed partial class RecompilerService
{
    /// <summary>Bump whenever generated code semantics change so caches get rebuilt.</summary>
    public const int RecompilerVersion = 3;

    /// <summary>True when a cached recompiled assembly exists for this ROM and recompiler version.</summary>
    public static bool IsUpToDate(byte[] rom) => RecompCache.IsValid(rom, RecompilerVersion);

    public Task<RecompResult> RecompileAsync(byte[] rom, IProgress<RecompProgress>? progress, CancellationToken ct = default)
        => Task.Run(() => Recompile(rom, progress, ct), ct);
}
