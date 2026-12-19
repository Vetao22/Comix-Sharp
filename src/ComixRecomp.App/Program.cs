using Avalonia;
using Avalonia.Platform;
using ComixRecomp.App.ViewModels;
using ComixRecomp.App.Views;
using ComixRecomp.Core;
using ComixRecomp.Core.Rom;
using ComixRecomp.Recompiler;
using ComixRecomp.Runtime;

namespace ComixRecomp.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string? dataDir = GetArgValue(args, "--data-dir");
        if (!string.IsNullOrWhiteSpace(dataDir))
            AppPaths.SetDataDir(dataDir);

        if (args.Contains("--prepare"))
            return RunPrepare(args);

        if (args.Contains("--play"))
            return GameHost.Run(GameLaunchOptions.FromArgs(args));

        if (args.Contains("--selftest"))
            return RunSelfTest();

        string? romArg = GetArgValue(args, "--rom") ?? GetArgValue(args, "--game");
        if (!string.IsNullOrWhiteSpace(romArg) && File.Exists(romArg))
        {
            AppPaths.EnsureAll();
            RomStore.Import(romArg);
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static int RunPrepare(string[] args)
    {
        AppPaths.EnsureAll();
        string? romArg = GetArgValue(args, "--rom") ?? GetArgValue(args, "--game");
        if (!string.IsNullOrWhiteSpace(romArg))
        {
            var importRes = RomStore.Import(romArg);
            if (!importRes.IsOk)
            {
                Console.Error.WriteLine($"ROM import failed: {importRes.Message}");
                return 1;
            }
        }

        if (!RomStore.HasValidRom())
        {
            Console.Error.WriteLine("No valid Comix Zone (USA) ROM found.");
            return 1;
        }

        byte[] rom = RomStore.Load();
        string sketchDir = Path.Combine(AppPaths.TexturePackDir, "sprites", "sketch");
        bool hasSprites = Directory.Exists(sketchDir) && Directory.EnumerateFiles(sketchDir, "*.png").Any();
        if (RecompilerService.IsUpToDate(rom) && File.Exists(AppPaths.TexturePackMetaPath) && hasSprites)
        {
            Console.WriteLine("Prepare OK: native recompiled assembly and texture pack already up to date.");
            return 0;
        }

        Console.WriteLine("Preparing Comix Zone static recompilation...");
        var svc = new RecompilerService();
        var progress = new Progress<RecompProgress>(p =>
            Console.WriteLine($"[{p.Fraction:P0}] {p.Stage}: {p.Detail}"));
        var res = svc.RecompileAsync(rom, progress).GetAwaiter().GetResult();
        if (!res.Success)
        {
            Console.Error.WriteLine($"Prepare failed: {res.Message}");
            return 1;
        }

        Console.WriteLine($"Prepare OK: {res.Functions} functions, {res.Blocks} blocks, {res.Instructions} instructions.");
        return 0;
    }

    private static int RunSelfTest()
    {
        BuildAvaloniaApp().SetupWithoutStarting();

        var capaUri = new Uri("avares://ComixSharp/Assets/Capa.png");
        var ctrlUri = new Uri("avares://ComixSharp/Assets/Controle.png");
        var gpUri = new Uri("avares://ComixSharp/Assets/GameplayPreview.png");
        var iconUri = new Uri("avares://ComixSharp/Assets/icon.png");
        if (!AssetLoader.Exists(capaUri))
            throw new FileNotFoundException("Missing Avalonia asset", capaUri.ToString());
        if (!AssetLoader.Exists(ctrlUri))
            throw new FileNotFoundException("Missing Avalonia asset", ctrlUri.ToString());
        if (!AssetLoader.Exists(gpUri))
            throw new FileNotFoundException("Missing Avalonia asset", gpUri.ToString());
        if (!AssetLoader.Exists(iconUri))
            throw new FileNotFoundException("Missing Avalonia asset", iconUri.ToString());

        var shell = new ShellViewModel();
        _ = shell.HomeVm;
        _ = shell.SaveStatesVm;
        _ = shell.SettingsVm;
        _ = shell.AboutVm;

        _ = new MainWindow { DataContext = shell };
        _ = new HomeView { DataContext = shell.HomeVm };
        _ = new SettingsView { DataContext = shell.SettingsVm };
        if (shell.SettingsVm.ShaderPreviewImage == null)
            throw new InvalidOperationException("ShaderPreviewImage failed to render.");

        VerifyInputRemapping();

        Console.WriteLine($"SELFTEST OK (Root={shell.CurrentRoot.GetType().Name}, Assets=4, Preview={shell.SettingsVm.ShaderPreviewImage.PixelSize}, InputRemap=OK)");
        return 0;
    }

    private static void VerifyInputRemapping()
    {
        // Case 1: Remap Left -> A with A explicitly unbound (must NOT fall back to default A -> Key.A)
        var s1 = new Core.Config.InputSettings();
        s1.Keyboard["Left"] = "A";
        s1.Keyboard["A"] = "";
        var m1 = new Runtime.Input.InputMapper(s1);
        if (!m1.KeyMap.TryGetValue(Core.Input.GenesisButtons.Left, out var kLeft1) || kLeft1 != Silk.NET.Input.Key.A)
            throw new InvalidOperationException("Left was not mapped to Key.A");
        if (m1.KeyMap.ContainsKey(Core.Input.GenesisButtons.A))
            throw new InvalidOperationException("Button A remained bound after unbinding!");

        // Case 2: Legacy duplicate Left -> A while A still holds "A" (remapped Left must win, never dual-function)
        var s2 = new Core.Config.InputSettings();
        s2.Keyboard["Left"] = "A";
        var m2 = new Runtime.Input.InputMapper(s2);
        int countKeyA = m2.KeyMap.Values.Count(k => k == Silk.NET.Input.Key.A);
        if (countKeyA != 1 || m2.KeyMap[Core.Input.GenesisButtons.Left] != Silk.NET.Input.Key.A)
            throw new InvalidOperationException("Duplicate Key.A binding leaked across buttons!");

        // Case 3: Avalonia key name aliases -> Silk.NET Key
        if (!Runtime.Input.InputMapper.TryParseKey("Return", out var kEnter) || kEnter != Silk.NET.Input.Key.Enter)
            throw new InvalidOperationException("Alias Return -> Enter failed");
        if (!Runtime.Input.InputMapper.TryParseKey("Back", out var kBack) || kBack != Silk.NET.Input.Key.Backspace)
            throw new InvalidOperationException("Alias Back -> Backspace failed");
        if (!Runtime.Input.InputMapper.TryParseKey("LeftShift", out var kLShift) || kLShift != Silk.NET.Input.Key.ShiftLeft)
            throw new InvalidOperationException("Alias LeftShift -> ShiftLeft failed");
        if (!Runtime.Input.InputMapper.TryParseKey("D1", out var kD1) || kD1 != Silk.NET.Input.Key.Number1)
            throw new InvalidOperationException("Alias D1 -> Number1 failed");
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.Ordinal))
                return args[i + 1];
        }
        return null;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
