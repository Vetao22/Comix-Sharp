using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace ComixRecomp.Recompiler;

/// <summary>Compiles emitted C# sources into a native-optimized .NET assembly using Roslyn.</summary>
public static class RoslynCompiler
{
    public static (bool Success, string ErrorLog) Compile(
        IReadOnlyList<(string FileName, string Source)> files,
        string outputDllPath)
    {
        var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var trees = files
            .AsParallel()
            .AsOrdered()
            .Select(f => CSharpSyntaxTree.ParseText(f.Source, parseOpts, f.FileName))
            .ToArray();

        var refs = CollectReferences();
        var compOpts = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithOptimizationLevel(OptimizationLevel.Release)
            .WithAllowUnsafe(true)
            .WithConcurrentBuild(true);

        var compilation = CSharpCompilation.Create(
            "ComixZone.Recompiled",
            syntaxTrees: trees,
            references: refs,
            options: compOpts);

        string dir = Path.GetDirectoryName(outputDllPath)!;
        Directory.CreateDirectory(dir);
        string tmp = outputDllPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);

        using (var fs = File.Create(tmp))
        {
            var res = compilation.Emit(fs);
            if (!res.Success)
            {
                var errs = res.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Take(15)
                    .Select(d => d.ToString());
                return (false, string.Join(Environment.NewLine, errs));
            }
        }

        File.Move(tmp, outputDllPath, overwrite: true);
        return (true, "");
    }

    private static List<MetadataReference> CollectReferences()
    {
        var list = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(path) && seen.Add(Path.GetFileName(path)))
                    list.Add(MetadataReference.CreateFromFile(path));
            }
        }

        string coreLoc = typeof(ComixRecomp.Core.Cpu.M68k).Assembly.Location;
        if (!string.IsNullOrEmpty(coreLoc) && File.Exists(coreLoc) && seen.Add(Path.GetFileName(coreLoc)))
            list.Add(MetadataReference.CreateFromFile(coreLoc));

        return list;
    }
}
