using System.Diagnostics;
using System.Security.Cryptography;
using ComixRecomp.Core;

namespace ComixRecomp.Recompiler;

public sealed partial class RecompilerService
{
    private RecompResult Recompile(byte[] rom, IProgress<RecompProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            AppPaths.EnsureAll();
            ct.ThrowIfCancellationRequested();

            progress?.Report(new("Analyzing ROM", 0.12, "Verifying header and 68000 exception vectors..."));
            string sha1 = Convert.ToHexString(SHA1.HashData(rom));

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Discovering code", 0.30, "Mapping functions, thread pointers, and TRAP #1 tables..."));
            var analysis = RomAnalyzer.Analyze(rom);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Generating C#", 0.52,
                $"Emitting {analysis.Instructions.Count:N0} instructions across {analysis.Blocks.Count:N0} basic blocks..."));
            var files = CSharpEmitter.Emit(rom, analysis);

            if (Directory.Exists(AppPaths.RecompSourceDir))
                Directory.Delete(AppPaths.RecompSourceDir, recursive: true);
            Directory.CreateDirectory(AppPaths.RecompSourceDir);
            foreach (var (name, src) in files)
                File.WriteAllText(Path.Combine(AppPaths.RecompSourceDir, name), src);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Compiling with Roslyn", 0.78, $"Compiling {files.Count} C# units in Release mode..."));
            var (ok, err) = RoslynCompiler.Compile(files, AppPaths.RecompAssemblyPath);
            if (!ok)
            {
                return new RecompResult(false, $"Roslyn compilation error:\n{err}",
                    analysis.Functions.Count, analysis.Blocks.Count, analysis.Instructions.Count, sw.Elapsed, "");
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Saving cache", 0.95, "Writing manifest and native assembly cache..."));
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
