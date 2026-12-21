using System.Text.Json;
using System.Text.Json.Serialization;

namespace ComixRecomp.Core.Config;

public enum UpscaleFilter { Nearest, SharpBilinear, Xbr, ScaleFx, Mmpx }
public enum AntiAliasing { None, Fxaa, Smaa }
public enum AspectMode { Widescreen16x9, Widescreen16x10, Ultrawide21x9, SuperUltrawide32x9, Original4x3, PixelPerfect, Stretch }
public enum AudioProfile { Original, Remastered }
public enum GamepadLayout { Standard, GenesisSixButton }

public sealed class GraphicsSettings
{
    /// <summary>Internal render scale (1 = base resolution, 4 = 1600x896 at 16:9 matching 4x HD atlas).</summary>
    public int RenderScale { get; set; } = 4;
    public UpscaleFilter Filter { get; set; } = UpscaleFilter.Xbr;
    public AntiAliasing AntiAliasing { get; set; } = AntiAliasing.Smaa;
    public AspectMode Aspect { get; set; } = AspectMode.Widescreen16x9;
    /// <summary>Renders interpolated frames between the 60 Hz game ticks to match high refresh displays.</summary>
    public bool HighFrameRate { get; set; } = true;
    /// <summary>0 = unlimited (vsync controls), otherwise target FPS.</summary>
    public int FrameRateCap { get; set; } = 0;
    public bool VSync { get; set; } = true;
    public bool Fullscreen { get; set; } = false;
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 720;
    /// <summary>Remaster: per-layer upscaling with soft ink outlines, color grading that keeps the comic look.</summary>
    public bool RemasterGraphics { get; set; } = true;
    public float Saturation { get; set; } = 1.08f;
    public float InkStrength { get; set; } = 0.35f;
    /// <summary>0 = off. Optional CRT scanline mask for purists.</summary>
    public float ScanlineIntensity { get; set; } = 0f;
    public bool UseTexturePacks { get; set; } = true;

    // ---- Toggleable Comic-Book Remaster Enhancements ----
    public bool VectorInkOutline { get; set; } = true;
    public bool SelectiveBloom { get; set; } = true;
    public bool HdParticles { get; set; } = true;
    public bool DeDithering { get; set; } = true;
}

public sealed class AudioSettings
{
    public float MasterVolume { get; set; } = 0.85f;
    public AudioProfile Profile { get; set; } = AudioProfile.Remastered;
    public float StereoWidth { get; set; } = 0.35f;
    public float Reverb { get; set; } = 0.15f;
    public float BassBoost { get; set; } = 0.2f;
    public int OutputRate { get; set; } = 48000;
    public int LatencyMs { get; set; } = 60;
    public bool SeparateSfxChannels { get; set; } = true;
}

public sealed class InputSettings
{
    /// <summary>Genesis button name (Up, Down, Left, Right, A, B, C, X, Y, Z, Start, Mode) -> keyboard key name.</summary>
    public Dictionary<string, string> Keyboard { get; set; } = new()
    {
        ["Up"] = "Up", ["Down"] = "Down", ["Left"] = "Left", ["Right"] = "Right",
        ["A"] = "A", ["B"] = "S", ["C"] = "D", ["X"] = "Q", ["Y"] = "W", ["Z"] = "E",
        ["Start"] = "Enter", ["Mode"] = "Backspace",
    };
    public bool SixButtonPad { get; set; } = true;
    public GamepadLayout GamepadLayout { get; set; } = GamepadLayout.GenesisSixButton;
    public float GamepadDeadzone { get; set; } = 0.30f;
    public bool EnableGenericJoysticks { get; set; } = true;
}

public sealed class CheatSettings
{
    public bool Enabled { get; set; } = false;
    public bool Invincibility { get; set; } = false;
    public bool InfiniteHealth { get; set; } = false;
    public bool StageSelect { get; set; } = false;
    public bool UnlimitedContinues { get; set; } = false;
    public string CustomParCodes { get; set; } = "";
}

public sealed class GameSettings
{
    public GraphicsSettings Graphics { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public InputSettings Input { get; set; } = new();
    public CheatSettings Cheats { get; set; } = new();
    public string Language { get; set; } = "en-US";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static GameSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(AppPaths.SettingsPath), Json) ?? new();
                loaded.Graphics ??= new();
                loaded.Audio ??= new();
                loaded.Input ??= new();
                loaded.Cheats ??= new();
                return loaded;
            }
        }
        catch { /* fall through to defaults */ }
        return new();
    }

    public void Save()
    {
        AppPaths.EnsureAll();
        File.WriteAllText(AppPaths.SettingsPath, JsonSerializer.Serialize(this, Json));
    }
}
