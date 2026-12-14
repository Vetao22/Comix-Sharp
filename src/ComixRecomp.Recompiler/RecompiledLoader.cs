using System.Reflection;
using System.Runtime.Loader;
using ComixRecomp.Core;
using ComixRecomp.Core.Cpu;

namespace ComixRecomp.Recompiler;

/// <summary>Loads the cached recompiled assembly into a collectible load context and binds TryRun.</summary>
public sealed class RecompiledAssemblyHandle : IDisposable
{
    private readonly AssemblyLoadContext _alc;
    public Func<M68k, int, bool> TryRun { get; }

    private RecompiledAssemblyHandle(AssemblyLoadContext alc, Func<M68k, int, bool> tryRun)
    {
        _alc = alc;
        TryRun = tryRun;
    }

    public static RecompiledAssemblyHandle? TryLoad(string? dllPath = null)
    {
        dllPath ??= AppPaths.RecompAssemblyPath;
        if (!File.Exists(dllPath)) return null;

        var alc = new AssemblyLoadContext("ComixZoneRecompiled", isCollectible: true);
        try
        {
            // Load from bytes so the DLL file isn't locked on Windows during subsequent recompiles
            byte[] bytes = File.ReadAllBytes(dllPath);
            Assembly asm = alc.LoadFromStream(new MemoryStream(bytes));
            var type = asm.GetType("ComixZone.Recompiled.Program");
            var method = type?.GetMethod("TryRun", BindingFlags.Public | BindingFlags.Static);
            if (method == null) { alc.Unload(); return null; }
            var del = method.CreateDelegate<Func<M68k, int, bool>>();
            return new RecompiledAssemblyHandle(alc, del);
        }
        catch
        {
            alc.Unload();
            return null;
        }
    }

    public void Dispose() => _alc.Unload();
}
