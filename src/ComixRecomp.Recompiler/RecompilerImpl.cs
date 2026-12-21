using System.Diagnostics;
using System.Security.Cryptography;
using ComixRecomp.Core;
using ComixRecomp.Core.TexturePack;

namespace ComixRecomp.Recompiler;

public sealed partial class RecompilerService
{
    private RecompResult Recompile(byte[] rom, IProgress<RecompProgress>? progress, CancellationToken ct, bool forceFullRecompile)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            AppPaths.EnsureAll();
            ct.ThrowIfCancellationRequested();

            progress?.Report(new("Analyzing ROM", 0.10, "Verifying header and 68000 exception vectors..."));
            string sha1 = Convert.ToHexString(SHA1.HashData(rom));

            if (!forceFullRecompile && RecompCache.IsValid(rom, RecompilerVersion))
            {
                string sketchDir = Path.Combine(AppPaths.TexturePackDir, "sprites", "sketch");
                bool hasSprites = Directory.Exists(sketchDir) && Directory.EnumerateFiles(sketchDir, "*.png").Any();
                if (!File.Exists(AppPaths.TexturePackMetaPath) || !hasSprites)
                    TexturePackInitializer.ExportInitialPack(rom, sha1, progress, ct);
                else
                    TexturePackDumper.EnsureHierarchy(AppPaths.TexturePackDir);

                var prev = RecompCache.ReadManifest();
                sw.Stop();
                progress?.Report(new("Done", 1.0, $"Ready from cache in {sw.Elapsed.TotalSeconds:F2}s"));
                return new RecompResult(true, "Loaded cached native assembly.",
                    prev?.Functions ?? 0, prev?.Blocks ?? 0, prev?.Instructions ?? 0,
                    sw.Elapsed, AppPaths.RecompAssemblyPath);
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Discovering code", 0.24, "Mapping functions, thread pointers, and TRAP #1 tables..."));
            var patchedRom = ComixRecomp.Core.Rom.WidescreenRomPatcher.CreatePatchedCopy(rom);
            var analysis = RomAnalyzer.Analyze(patchedRom);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Generating C#", 0.40,
                $"Emitting {analysis.Instructions.Count:N0} instructions across {analysis.Blocks.Count:N0} basic blocks..."));
            var files = CSharpEmitter.Emit(patchedRom, analysis);

            if (Directory.Exists(AppPaths.RecompSourceDir))
                Directory.Delete(AppPaths.RecompSourceDir, recursive: true);
            Directory.CreateDirectory(AppPaths.RecompSourceDir);
            foreach (var (name, src) in files)
                File.WriteAllText(Path.Combine(AppPaths.RecompSourceDir, name), src);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Compiling with Roslyn", 0.58, $"Compiling {files.Count} C# units in Release mode..."));
            var (ok, err) = RoslynCompiler.Compile(files, AppPaths.RecompAssemblyPath);
            if (!ok)
            {
                return new RecompResult(false, $"Roslyn compilation error:\n{err}",
                    analysis.Functions.Count, analysis.Blocks.Count, analysis.Instructions.Count, sw.Elapsed, "");
            }

            ct.ThrowIfCancellationRequested();
            TexturePackInitializer.ExportInitialPack(rom, sha1, progress, ct);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Saving cache", 0.98, "Writing manifest and native assembly cache..."));
            sw.Stop();

            RecompCache.WriteManifest(new RecompManifest
            {
                RomSha1 = sha1,
                RecompilerVersion = RecompilerVersion,
                Functions = analysis.Functions.Count,
                Blocks = analysis.Blocks.Count,
                Instructions = analysis.Instructions.Count,
                CreatedUtc = DateTime.UtcNow,
                ElapsedMs = sw.ElapsedMilliseconds,
            });

            progress?.Report(new("Done", 1.0, $"Recompiled in {sw.Elapsed.TotalSeconds:F2}s"));
            return new RecompResult(true, "Recompilation completed successfully.",
                analysis.Functions.Count, analysis.Blocks.Count, analysis.Instructions.Count,
                sw.Elapsed, AppPaths.RecompAssemblyPath);
        }
        catch (OperationCanceledException)
        {
            return new RecompResult(false, "Recompilation canceled by user.", 0, 0, 0, sw.Elapsed, "");
        }
        catch (Exception ex)
        {
            return new RecompResult(false, $"Recompilation failed: {ex.Message}", 0, 0, 0, sw.Elapsed, "");
        }
    }
}
