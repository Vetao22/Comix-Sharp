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
        if (RecompilerService.IsUpToDate(rom))
        {
            Console.WriteLine("Prepare OK: native recompiled assembly already up to date.");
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

        Console.WriteLine($"SELFTEST OK (Root={shell.CurrentRoot.GetType().Name}, Assets=4, Preview={shell.SettingsVm.ShaderPreviewImage.PixelSize})");
        return 0;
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
