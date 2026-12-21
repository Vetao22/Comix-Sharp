using System.Diagnostics;
using System.Reflection;
using ComixRecomp.Core;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.Rom;
using ComixRecomp.Core.SaveStates;
using ComixRecomp.Core.TexturePack;
using ComixRecomp.Core.Video;
using ComixRecomp.Recompiler;
using ComixRecomp.Runtime.Audio;
using ComixRecomp.Runtime.Input;
using ComixRecomp.Runtime.Video;
using Silk.NET.Core;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace ComixRecomp.Runtime;

public static partial class GameHost
{
    private const double NtscFrameSeconds = 1.0 / 59.9227;
    private const string GameDisplayName = "Comix Sharp";

    private static int RunImpl(GameLaunchOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.DataDir))
            AppPaths.SetDataDir(options.DataDir);

        AppPaths.EnsureAll();

        if (!string.IsNullOrWhiteSpace(options.RomPath) && File.Exists(options.RomPath))
        {
            var res = RomStore.Import(options.RomPath);
            if (!res.IsOk)
                throw new InvalidOperationException(res.Message);
        }

        byte[] rom = RomStore.Load();
        if (!options.ForceInterpreter && !RecompilerService.IsUpToDate(rom))
        {
            var recompResult = new RecompilerService().RecompileAsync(rom, null).GetAwaiter().GetResult();
            if (!recompResult.Success)
                throw new InvalidOperationException($"Recompilation failed: {recompResult.Message}");
        }

        var settings = GameSettings.Load();
        if (options.FullscreenOverride.HasValue) settings.Graphics.Fullscreen = options.FullscreenOverride.Value;
        if (options.TargetFpsOverride.HasValue) settings.Graphics.FrameRateCap = options.TargetFpsOverride.Value;
        if (options.AspectOverride.HasValue) settings.Graphics.Aspect = options.AspectOverride.Value;
        if (options.CheatsOverride.HasValue) settings.Cheats.Enabled = options.CheatsOverride.Value;

        using var recompHandle = options.ForceInterpreter ? null : RecompiledAssemblyHandle.TryLoad();
        var texturePack = new TexturePackRuntime(AppPaths.TexturePackDir);
        if (settings.Graphics.UseTexturePacks)
            texturePack.Reload();
        var textureDumper = new TexturePackDumper(AppPaths.TexturePackDir);

        var machine = new GenesisMachine(rom, settings.Audio.OutputRate, recompHandle?.TryRun);
        machine.SetAspectMode(settings.Graphics.Aspect);
        machine.Joypad.SixButtonPort1 = true;
        machine.Cheats.Settings = settings.Cheats;
        machine.Vdp.TexturePack = texturePack;
        machine.Vdp.CaptureHdLookup = settings.Graphics.UseTexturePacks;
        ApplyAudioSettings(machine, settings.Audio);

        if (options.LoadSlot >= 0)
        {
            string sp = SaveStateManager.StatePath(options.LoadSlot);
            if (File.Exists(sp))
            {
                using var fs = File.OpenRead(sp);
                machine.LoadState(fs);
            }
        }

        bool useVSync = settings.Graphics.VSync && settings.Graphics.FrameRateCap > 0 && settings.Graphics.FrameRateCap <= 60;
        var winOpts = WindowOptions.Default;
        winOpts.Title = $"{GameDisplayName} | {settings.Graphics.WindowWidth}x{settings.Graphics.WindowHeight} | 60 FPS";
        winOpts.Size = new Vector2D<int>(settings.Graphics.WindowWidth, settings.Graphics.WindowHeight);
        winOpts.VSync = useVSync;
        winOpts.WindowState = settings.Graphics.Fullscreen ? WindowState.Fullscreen : WindowState.Maximized;
        winOpts.UpdatesPerSecond = 0;
        winOpts.FramesPerSecond = 0;

        using IWindow window = Window.Create(winOpts);
        GlRenderer? renderer = null;
        HudOverlay? hud = null;
        ParticleSystem? particles = null;
        IInputContext? input = null;
        OpenAlAudioOutput? audio = null;
        var mapper = new InputMapper(settings.Input);

        bool wasInGameplay = false;
        bool initialWindowApplied = false;
        bool isFullscreen = settings.Graphics.Fullscreen;

        int currentSlot = Math.Clamp(options.LoadSlot >= 0 ? options.LoadSlot : 0, 0, SaveStateManager.SlotCount - 1);
        bool paused = false;
        string toast = recompHandle != null ? "RECOMPILED MODE ACTIVE" : "INTERPRETER MODE";
        double toastTimer = 3.0;
        double accum = 0;
        double fpsTimer = 0;
        int fpsFrames = 0;
        int displayFps = settings.Graphics.FrameRateCap > 0 ? settings.Graphics.FrameRateCap : 60;
        var sw = Stopwatch.StartNew();
        double lastTime = 0;
        double nextFrameDeadline = 0;
        string lastTitle = winOpts.Title;

        void ShowToast(string msg) { toast = msg; toastTimer = 2.5; }

        void UpdateWindowTitle()
        {
            int fbW = Math.Max(1, window.FramebufferSize.X);
            int fbH = Math.Max(1, window.FramebufferSize.Y);
            string nextTitle = $"{GameDisplayName} | {fbW}x{fbH} | {displayFps} FPS";
            if (!string.Equals(nextTitle, lastTitle, StringComparison.Ordinal))
            {
                lastTitle = nextTitle;
                window.Title = nextTitle;
            }
        }

        void TogglePause()
        {
            paused = !paused;
            if (paused) audio?.Pause();
            else audio?.Resume();
        }

        void SaveToSlot(int slot)
        {
            string statePath = SaveStateManager.StatePath(slot);
            string shotPath = SaveStateManager.ShotPath(slot);
            using (var fs = File.Create(statePath))
                machine.SaveState(fs);
            PngEncoder.SaveRgba(shotPath, machine.CurrentFramebuffer, machine.FrameWidth, Vdp.ScreenHeight);
            SaveStateManager.WriteMeta(slot, $"Slot {slot}", machine.FrameCount);
            ShowToast($"SAVE SLOT {slot} SAVED");
        }

        void LoadFromSlot(int slot)
        {
            string statePath = SaveStateManager.StatePath(slot);
            if (!File.Exists(statePath)) { ShowToast($"SLOT {slot} EMPTY"); return; }
            using var fs = File.OpenRead(statePath);
            machine.LoadState(fs);
            renderer?.ResetFrames(machine.PreviousFramebuffer, machine.CurrentFramebuffer, machine.Vdp.LayerMap, machine.FrameWidth);
            if (machine.Vdp.CaptureHdLookup)
                renderer?.UploadHdLookup(machine.Vdp.HdLookupBuffer);
            particles?.Clear();
            wasInGameplay = false;
            ShowToast($"SAVE SLOT {slot} LOADED");
        }

        window.Resize += _ => UpdateWindowTitle();

        window.Load += () =>
        {
            TryApplyWindowIcon(window);
            var gl = GL.GetApi(window);
            window.VSync = useVSync;
            renderer = new GlRenderer(gl, machine.FrameWidth, settings.Graphics.RenderScale);
            if (settings.Graphics.UseTexturePacks)
                renderer.UploadHdAtlasTiles(texturePack, maxPerFrame: TexturePackRuntime.MaxAtlasSlots);
            renderer.ResetFrames(machine.PreviousFramebuffer, machine.CurrentFramebuffer, machine.Vdp.LayerMap, machine.FrameWidth);
            if (machine.Vdp.CaptureHdLookup)
                renderer.UploadHdLookup(machine.Vdp.HdLookupBuffer);
            hud = new HudOverlay(gl);
            particles = new ParticleSystem(gl);

            GamepadDatabase.InstallExtraMappings();
            input = window.CreateInput();
            input.ConnectionChanged += (device, connected) =>
            {
                if (device is IGamepad or IJoystick)
                {
                    string devName = string.IsNullOrWhiteSpace(device.Name) ? "Controller" : device.Name.Trim();
                    ShowToast(connected ? $"CONTROLLER CONNECTED: {devName.ToUpperInvariant()}" : "CONTROLLER DISCONNECTED");
                }
            };

            audio = new OpenAlAudioOutput(settings.Audio.OutputRate);
            if (!audio.IsAvailable)
                ShowToast("AUDIO DEVICE UNAVAILABLE");

            if (!settings.Graphics.Fullscreen)
            {
                if (window.Monitor != null)
                {
                    var monSize = window.Monitor.Bounds.Size;
                    int maxW = Math.Max(640, monSize.X - 40);
                    int maxH = Math.Max(480, monSize.Y - 80);
                    if (window.Size.X > maxW || window.Size.Y > maxH)
                        window.Size = new Vector2D<int>(Math.Min(window.Size.X, maxW), Math.Min(window.Size.Y, maxH));
                }
                window.Center();
                if (window.WindowState != WindowState.Maximized)
                    window.WindowState = WindowState.Maximized;
            }

            UpdateWindowTitle();

            for (int kbIdx = 0; kbIdx < input.Keyboards.Count; kbIdx++)
            {
                input.Keyboards[kbIdx].KeyDown += (_, key, _) =>
                {
                    if (key == Key.Escape)
                    {
                        TogglePause();
                        return;
                    }
                    if (paused && key == Key.Q) { window.Close(); return; }
                    if (key == Key.F2)
                    {
                        texturePack.Reload();
                        renderer?.UploadHdAtlasTiles(texturePack, maxPerFrame: TexturePackRuntime.MaxAtlasSlots);
                        machine.Vdp.CaptureHdLookup = settings.Graphics.UseTexturePacks;
                        ShowToast($"TEXTURE PACK RELOADED ({texturePack.EditedEntryCount} EDITED)");
                    }
                    else if (key == Key.F3)
                    {
                        int added = textureDumper.DumpFrame(machine.Vdp, machine.Cpu.Ram, "VRAM/VDP");
                        textureDumper.Save();
                        ShowToast($"FRAME DUMPED (+{added} NEW ASSETS)");
                    }
                    else if (key == Key.F4)
                    {
                        settings.Cheats.Enabled = !settings.Cheats.Enabled;
                        settings.Save();
                        ShowToast(settings.Cheats.Enabled ? "CHEATS: ON" : "CHEATS: OFF");
                    }
                    else if (key == Key.F5) SaveToSlot(currentSlot);
                    else if (key == Key.F6) { currentSlot = (currentSlot + 1) % SaveStateManager.SlotCount; ShowToast($"ACTIVE SLOT: {currentSlot}"); }
                    else if (key == Key.F7) LoadFromSlot(currentSlot);
                    else if (key == Key.F8)
                    {
                        var values = Enum.GetValues<AspectMode>();
                        int idx = ((int)settings.Graphics.Aspect + 1) % values.Length;
                        settings.Graphics.Aspect = values[idx];
                        machine.SetAspectMode(settings.Graphics.Aspect);
                        renderer?.ResetFrames(machine.PreviousFramebuffer, machine.CurrentFramebuffer, machine.Vdp.LayerMap, machine.FrameWidth);
                        if (machine.Vdp.CaptureHdLookup)
                            renderer?.UploadHdLookup(machine.Vdp.HdLookupBuffer);
                        settings.Save();
                        ShowToast($"ASPECT: {settings.Graphics.Aspect.ToString().ToUpperInvariant()}");
                    }
                    else if (key == Key.F9)
                    {
                        settings.Graphics.RemasterGraphics = !settings.Graphics.RemasterGraphics;
                        machine.Vdp.CaptureHdLookup = settings.Graphics.UseTexturePacks;
                        settings.Save();
                        ShowToast(settings.Graphics.RemasterGraphics ? "REMASTER GFX: ON" : "ORIGINAL GFX");
                    }
                    else if (key == Key.F10)
                    {
                        settings.Audio.Profile = settings.Audio.Profile == AudioProfile.Remastered
                            ? AudioProfile.Original : AudioProfile.Remastered;
                        ApplyAudioSettings(machine, settings.Audio);
                        settings.Save();
                        ShowToast(settings.Audio.Profile == AudioProfile.Remastered ? "AUDIO: REMASTERED" : "AUDIO: ORIGINAL");
                    }
                    else if (key == Key.F11)
                    {
                        isFullscreen = !isFullscreen;
                        if (isFullscreen)
                        {
                            window.WindowState = WindowState.Fullscreen;
                        }
                        else
                        {
                            window.WindowState = WindowState.Normal;
                            int targetW = settings.Graphics.WindowWidth;
                            int targetH = settings.Graphics.WindowHeight;
                            if (window.Monitor != null)
                            {
                                var monSize = window.Monitor.Bounds.Size;
                                targetW = Math.Clamp(targetW, 640, Math.Max(640, monSize.X - 40));
                                targetH = Math.Clamp(targetH, 480, Math.Max(480, monSize.Y - 80));
                            }
                            window.Size = new Vector2D<int>(targetW, targetH);
                            window.Center();
                            window.WindowState = WindowState.Maximized;
                        }
                        settings.Graphics.Fullscreen = isFullscreen;
                        settings.Save();
                        UpdateWindowTitle();
                    }
                    else if (key == Key.F12)
                    {
                        var values = Enum.GetValues<UpscaleFilter>();
                        int idx = ((int)settings.Graphics.Filter + 1) % values.Length;
                        settings.Graphics.Filter = values[idx];
                        settings.Save();
                        ShowToast($"FILTER: {settings.Graphics.Filter.ToString().ToUpperInvariant()}");
                    }
                };
            }
        };

        window.Render += _ =>
        {
            if (!initialWindowApplied)
            {
                initialWindowApplied = true;
                if (!settings.Graphics.Fullscreen && window.WindowState != WindowState.Maximized)
                {
                    window.Center();
                    window.WindowState = WindowState.Maximized;
                    UpdateWindowTitle();
                }
            }

            double now = sw.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - lastTime, 0.0, 0.1);
            lastTime = now;

            if (toastTimer > 0) toastTimer -= dt;
            fpsTimer += dt;
            fpsFrames++;
            if (fpsTimer >= 0.5)
            {
                displayFps = (int)Math.Round(fpsFrames / fpsTimer);
                fpsTimer = 0;
                fpsFrames = 0;
                UpdateWindowTitle();
            }

            if (input != null)
            {
                var menu = mapper.PollMenuActions(input);
                if (menu.TogglePause)
                    TogglePause();
                else if (paused && menu.Confirm)
                    TogglePause();
                else if (paused && menu.Quit)
                {
                    window.Close();
                    return;
                }
            }

            if (!paused && input != null)
            {
                var pad = mapper.Poll(input);
                machine.Joypad.Port1 = pad;
                string? xToast = mapper.ConsumeConnectionToast();
                if (xToast != null) ShowToast(xToast);
                accum += dt;
                if (accum > NtscFrameSeconds * 4.0) accum = NtscFrameSeconds;

                int steps = 0;

                while (accum >= NtscFrameSeconds && steps < 4)
                {
                    machine.RunFrame();
                    accum -= NtscFrameSeconds;
                    steps++;

                    var ram = machine.Cpu.Ram;
                    int hp = (ram[0xBF04] << 8) | ram[0xBF05];
                    wasInGameplay = hp > 0 && hp <= 0x0600;
                }

                if (steps > 0)
                {
                    renderer?.UploadFrame(machine.CurrentFramebuffer, machine.Vdp.LayerMap, machine.FrameWidth);
                    if (machine.Vdp.CaptureHdLookup)
                        renderer?.UploadHdLookup(machine.Vdp.HdLookupBuffer);
                }

                if (settings.Graphics.HdParticles)
                {
                    particles?.SampleGameplayEvents(
                        machine.PreviousFramebuffer, machine.CurrentFramebuffer, machine.Vdp.LayerMap,
                        machine.FrameWidth, Vdp.ScreenHeight, wasInGameplay);
                    particles?.Update((float)dt);
                }

                if (audio != null)
                    audio.Submit(machine.Sound);
            }

            int cap = settings.Graphics.FrameRateCap;
            bool allowInterp = !paused && settings.Graphics.HighFrameRate && (cap == 0 || cap > 60);
            float alpha = allowInterp ? (float)Math.Clamp(accum / NtscFrameSeconds, 0.0, 1.0) : 1f;

            int w = window.FramebufferSize.X;
            int h = window.FramebufferSize.Y;
            if (texturePack.HasPendingUploads)
                renderer?.UploadHdAtlasTiles(texturePack, maxPerFrame: 256);
            renderer?.Render(w, h, alpha, settings.Graphics);
            var vp = renderer?.LastViewport ?? (0, 0, w, h);

            if (settings.Graphics.HdParticles)
                particles?.Render(w, h, vp.x, vp.y, vp.w, vp.h);

            if (hud != null)
            {
                if (paused)
                {
                    hud.Begin();
                    hud.DrawRect(w * 0.5f - 210, h * 0.5f - 82, 420, 164, 0.08f, 0.08f, 0.12f, 0.90f);
                    hud.End(w, h, false);

                    hud.Begin();
                    hud.DrawText("PAUSED", w * 0.5f - 48, h * 0.5f - 58, 2f, 1f, 0.83f, 0f, 1f);
                    hud.DrawText("ESC / START: RESUME", w * 0.5f - 125, h * 0.5f - 16, 1.5f, 1f, 1f, 1f, 1f);
                    hud.DrawText("F2: RELOAD TEXTURES   F3: DUMP FRAME", w * 0.5f - 180, h * 0.5f + 12, 1.25f, 0.7f, 0.9f, 1f, 1f);
                    hud.DrawText("Q / BACK: RETURN TO LAUNCHER", w * 0.5f - 165, h * 0.5f + 42, 1.5f, 0.9f, 0.2f, 0.55f, 1f);
                    hud.End(w, h, true);
                }
                else if (toastTimer > 0)
                {
                    hud.Begin();
                    hud.DrawRect(16, 16, toast.Length * 12 + 24, 32, 0.06f, 0.06f, 0.1f, 0.85f);
                    hud.End(w, h, false);

                    hud.Begin();
                    hud.DrawText(toast, 28, 26, 1.5f, 1f, 0.85f, 0.1f, 1f);
                    hud.End(w, h, true);
                }
            }

            if (cap > 0)
            {
                double targetPeriod = 1.0 / cap;
                if (nextFrameDeadline <= 0 || sw.Elapsed.TotalSeconds - nextFrameDeadline > targetPeriod * 2.0)
                    nextFrameDeadline = sw.Elapsed.TotalSeconds + targetPeriod;
                else
                    nextFrameDeadline += targetPeriod;

                double remaining = nextFrameDeadline - sw.Elapsed.TotalSeconds;
                if (remaining > 0.002)
                {
                    int sleepMs = (int)((remaining - 0.0015) * 1000.0);
                    if (sleepMs > 0) Thread.Sleep(sleepMs);
                }
                while (sw.Elapsed.TotalSeconds < nextFrameDeadline)
                    Thread.SpinWait(64);
            }
            else
            {
                nextFrameDeadline = 0;
            }
        };

        window.Closing += () =>
        {
            audio?.Dispose();
            particles?.Dispose();
            hud?.Dispose();
            renderer?.Dispose();
            input?.Dispose();
        };

        window.Run();
        return 0;
    }

    private static void TryApplyWindowIcon(IWindow window)
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("icon_64.rgba", StringComparison.OrdinalIgnoreCase));
            if (resName == null) return;

            using var s = asm.GetManifestResourceStream(resName);
            if (s == null) return;
            const int expectedBytes = 64 * 64 * 4;
            byte[] rgba = new byte[expectedBytes];
            int total = 0;
            while (total < expectedBytes)
            {
                int read = s.Read(rgba, total, expectedBytes - total);
                if (read <= 0) break;
                total += read;
            }
            if (total != expectedBytes) return;

            var img = new RawImage(64, 64, rgba);
            window.SetWindowIcon(new ReadOnlySpan<RawImage>(in img));
        }
        catch
        {
            // Ignore on platforms/drivers that do not support runtime window icons
        }
    }

    private static void ApplyAudioSettings(GenesisMachine m, AudioSettings cfg)
    {
        var e = m.Sound.Enhancements;
        e.Remastered = cfg.Profile == AudioProfile.Remastered;
        e.MasterVolume = cfg.MasterVolume;
        e.StereoWidth = cfg.StereoWidth;
        e.Reverb = cfg.Reverb;
        e.BassBoost = cfg.BassBoost;
        e.SeparateSfxChannels = cfg.SeparateSfxChannels;
    }
}
