using ComixRecomp.Core.Config;

namespace ComixRecomp.Runtime;

public sealed class GameLaunchOptions
{
    /// <summary>Save-state slot to load right after boot, or -1.</summary>
    public int LoadSlot { get; set; } = -1;
    public bool ForceInterpreter { get; set; }
    public string? RomPath { get; set; }
    public string? DataDir { get; set; }
    public bool? FullscreenOverride { get; set; }
    public int? TargetFpsOverride { get; set; }
    public AspectMode? AspectOverride { get; set; }
    public bool? CheatsOverride { get; set; }

    public static GameLaunchOptions FromArgs(string[] args)
    {
        var o = new GameLaunchOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--load-slot" && i + 1 < args.Length && int.TryParse(args[i + 1], out var s))
                o.LoadSlot = s;
            else if (a == "--interpreter")
                o.ForceInterpreter = true;
            else if ((a == "--rom" || a == "--game") && i + 1 < args.Length)
                o.RomPath = args[++i];
            else if (a == "--data-dir" && i + 1 < args.Length)
                o.DataDir = args[++i];
            else if (a == "--fullscreen")
                o.FullscreenOverride = true;
            else if (a == "--windowed")
                o.FullscreenOverride = false;
            else if (a == "--fps" && i + 1 < args.Length && int.TryParse(args[i + 1], out var fps))
                o.TargetFpsOverride = Math.Max(0, fps);
            else if (a == "--widescreen")
                o.AspectOverride = AspectMode.Widescreen16x9;
            else if (a == "--4x3")
                o.AspectOverride = AspectMode.Original4x3;
            else if (a == "--cheats")
                o.CheatsOverride = true;
            else if (a == "--no-cheats")
                o.CheatsOverride = false;
        }
        return o;
    }

    public string[] ToArgs()
    {
        var l = new List<string> { "--play" };
        if (LoadSlot >= 0) { l.Add("--load-slot"); l.Add(LoadSlot.ToString()); }
        if (ForceInterpreter) l.Add("--interpreter");
        if (!string.IsNullOrWhiteSpace(RomPath)) { l.Add("--rom"); l.Add(RomPath); }
        if (!string.IsNullOrWhiteSpace(DataDir)) { l.Add("--data-dir"); l.Add(DataDir); }
        if (FullscreenOverride == true) l.Add("--fullscreen");
        else if (FullscreenOverride == false) l.Add("--windowed");
        if (TargetFpsOverride.HasValue) { l.Add("--fps"); l.Add(TargetFpsOverride.Value.ToString()); }
        if (AspectOverride == AspectMode.Widescreen16x9) l.Add("--widescreen");
        else if (AspectOverride == AspectMode.Original4x3) l.Add("--4x3");
        if (CheatsOverride == true) l.Add("--cheats");
        else if (CheatsOverride == false) l.Add("--no-cheats");
        return l.ToArray();
    }
}
