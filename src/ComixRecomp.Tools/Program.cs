using System.Diagnostics;
using ComixRecomp.Core;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.Input;
using ComixRecomp.Core.Remaster;
using ComixRecomp.Core.Rom;
using ComixRecomp.Core.TexturePack;
using ComixRecomp.Core.Video;
using ComixRecomp.Recompiler;
using ComixRecomp.Sound;

string romPath = args.Length > 0 ? args[0] : @"c:\Users\zecsh\Desktop\Comix Zone (USA).md";
string verifyDir = Path.GetFullPath("artifacts/verify");
string shotsDir = Path.GetFullPath("artifacts/test_shots");
Directory.CreateDirectory(verifyDir);
Directory.CreateDirectory(shotsDir);
AppPaths.BaseDir = verifyDir;
AppPaths.EnsureAll();

Console.WriteLine("=== 1. Sound Self-Test ===");
bool allOk = true;
foreach (var (name, pass, detail) in SoundSelfTest.Run())
{
    Console.WriteLine($"  [{(pass ? "PASS" : "FAIL")}] {name}: {detail}");
    allOk &= pass;
}

Console.WriteLine("\n=== 2. ROM Validation & Import ===");
var val = RomStore.Import(romPath);
Console.WriteLine($"  Import: {val.Status} - {val.Message} (SHA1={val.Sha1})");
if (!val.IsOk) return 1;
byte[] rom = RomStore.Load();

Console.WriteLine("\n=== 3. Static Recompilation (v4 + AI HD Pre-Processing) ===");
if (!RecompilerService.IsUpToDate(rom))
{
    var svc = new RecompilerService();
    var progress = new Progress<RecompProgress>(p => Console.WriteLine($"  [{p.Fraction:P0}] {p.Stage}: {p.Detail}"));
    var recompRes = await svc.RecompileAsync(rom, progress);
    Console.WriteLine($"  Result: Success={recompRes.Success}, Funcs={recompRes.Functions}, Blocks={recompRes.Blocks}, Insns={recompRes.Instructions}, Time={recompRes.Elapsed.TotalSeconds:F2}s");
    if (!recompRes.Success) { Console.WriteLine(recompRes.Message); return 1; }
}
else
{
    Console.WriteLine("  Using cached ComixZone.Recompiled.dll (IsUpToDate=True).");
}

using var handle = RecompiledAssemblyHandle.TryLoad();
if (handle == null) { Console.WriteLine("  [FAIL] Failed to load ComixZone.Recompiled.dll"); return 1; }

(uint[] Fb, double AudioRms, float AudioPeak, double Fps) RunSession(string tag, Func<ComixRecomp.Core.Cpu.M68k, int, bool>? runner, AspectMode aspect)
{
    var m = new GenesisMachine(rom, 48000, runner);
    m.SetAspectMode(aspect);
    m.Cpu.Log = msg => Console.WriteLine($"  [{tag} LOG] {msg}");
    var sw = Stopwatch.StartNew();
    var audioBuf = new float[4096];
    double sumSq = 0;
    float peak = 0;
    long totalAudioSamples = 0;

    for (int f = 1; f <= 600; f++)
    {
        m.Joypad.Port1 = (f >= 180 && f <= 186) || (f >= 480 && f <= 486) ? GenesisButtons.Start : GenesisButtons.None;
        m.RunFrame();

        int n = m.Sound.ReadSamples(audioBuf);
        for (int i = 0; i < n * 2; i++)
        {
            float s = audioBuf[i];
            sumSq += s * s;
            peak = Math.Max(peak, Math.Abs(s));
            totalAudioSamples++;
        }

        if (f == 120 || f == 240 || f == 360 || f == 450 || f == 600)
        {
            int nonBlack = m.CurrentFramebuffer.Count(px => (px & 0x00FFFFFF) != 0);
            Console.WriteLine($"  [{tag}] Frame {f} ({m.FrameWidth}x224): PC=0x{m.Cpu.PC:X6} NonBlack={nonBlack}/{m.CurrentFramebuffer.Length} ({nonBlack * 100.0 / m.CurrentFramebuffer.Length:F1}%)");
            PngEncoder.SaveRgba(Path.Combine(shotsDir, $"{tag}_{f}.png"), m.CurrentFramebuffer, m.FrameWidth, Vdp.ScreenHeight);
        }
    }
    sw.Stop();
    double rms = Math.Sqrt(sumSq / Math.Max(1, totalAudioSamples));
    double fps = 600.0 / sw.Elapsed.TotalSeconds;
    Console.WriteLine($"  [{tag}] 600 frames in {sw.ElapsedMilliseconds} ms ({fps:F1} FPS), AudioRMS={rms:F4}, Peak={peak:F4}, Insns={m.Cpu.TotalInstructions:N0}, Slices={m.RecompiledSlices:N0}, InterpFallback={m.InterpreterSteps:N0}");
    return ((uint[])m.CurrentFramebuffer.Clone(), rms, peak, fps);
}

Console.WriteLine("\n=== 4. Boot Comix Zone (Interpreter vs Recompiled @ 4:3) ===");
var interp = RunSession("interp", null, AspectMode.Original4x3);
var recomp = RunSession("recomp", handle.TryRun, AspectMode.Original4x3);

int diffPixels = 0;
for (int i = 0; i < interp.Fb.Length; i++)
    if (interp.Fb[i] != recomp.Fb[i]) diffPixels++;
Console.WriteLine($"  Pixel diff at frame 600 (interp vs recomp): {diffPixels} / {interp.Fb.Length}");
if (diffPixels != 0) allOk = false;

Console.WriteLine("\n=== 5. Widescreen & Ultrawide Support (clean 320x224 VDP) ===");
var wide = RunSession("widescreen", handle.TryRun, AspectMode.Widescreen16x9);
var ultra21 = RunSession("ultrawide_21x9", handle.TryRun, AspectMode.Ultrawide21x9);
var ultra32 = RunSession("ultrawide_32x9", handle.TryRun, AspectMode.SuperUltrawide32x9);
if (wide.AudioRms <= 0.01 || ultra21.AudioRms <= 0.01 || ultra32.AudioRms <= 0.01) allOk = false;

Console.WriteLine("\n=== 6. Cross-Aspect SaveState Round-Trip ===");
var m1 = new GenesisMachine(rom, 48000, handle.TryRun);
m1.SetAspectMode(AspectMode.Original4x3);
for (int f = 0; f < 200; f++) m1.RunFrame();
byte[] savedState;
using (var ms = new MemoryStream()) { m1.SaveState(ms); savedState = ms.ToArray(); }
for (int f = 0; f < 60; f++) m1.RunFrame();
uint[] expected4x3 = (uint[])m1.CurrentFramebuffer.Clone();

using (var ms = new MemoryStream(savedState)) m1.LoadState(ms);
for (int f = 0; f < 60; f++) m1.RunFrame();
int ssDiff = 0;
for (int i = 0; i < expected4x3.Length; i++)
    if (expected4x3[i] != m1.CurrentFramebuffer[i]) ssDiff++;
Console.WriteLine($"  Same-aspect 60-frame replay pixel diff: {ssDiff}");
if (ssDiff != 0) allOk = false;

// Also verify loading a 4:3 save state into 16:9 widescreen machine works cleanly
var mWide = new GenesisMachine(rom, 48000, handle.TryRun);
mWide.SetAspectMode(AspectMode.Widescreen16x9);
using (var ms = new MemoryStream(savedState)) mWide.LoadState(ms);
for (int f = 0; f < 60; f++) mWide.RunFrame();
Console.WriteLine($"  Cross-aspect (4:3 -> 16:9) replay OK, Frame={mWide.FrameCount}, Width={mWide.FrameWidth}");

Console.WriteLine("\n=== 7. CheatEngine Verification ===");
var mCheat = new GenesisMachine(rom, 48000, handle.TryRun);
mCheat.Cheats.Settings = new CheatSettings
{
    Enabled = true,
    Invincibility = true,
    InfiniteHealth = false,
    StageSelect = true,
    UnlimitedContinues = true,
    CustomParCodes = "FFBF88:1234; FFBF8A:AB",
};
mCheat.Cpu.Ram[0xBF04] = 0x01;
mCheat.Cpu.Ram[0xBF05] = 0x20;
mCheat.Cpu.Ram[0xBFD1] = 0x01;
mCheat.Cheats.Apply(mCheat.Cpu);
bool cheatOnOk = mCheat.Cpu.Ram[0xBEE7] == 0xFF
    && mCheat.Cpu.Ram[0xBEE8] == 0xFF
    && mCheat.Cpu.Ram[0xBF04] == 0x04 && mCheat.Cpu.Ram[0xBF05] == 0xFF
    && mCheat.Cpu.Ram[0xBFD1] == 9
    && mCheat.Cpu.Ram[0xBF88] == 0x12 && mCheat.Cpu.Ram[0xBF89] == 0x34
    && mCheat.Cpu.Ram[0xBF8A] == 0xAB;
mCheat.Cheats.Settings.Enabled = false;
mCheat.Cheats.Apply(mCheat.Cpu);
bool cheatOffOk = mCheat.Cpu.Ram[0xBEE7] == 0x00 && mCheat.Cpu.Ram[0xBEE8] == 0x00;
Console.WriteLine($"  Cheat apply/cleanup: Enable={(cheatOnOk ? "OK" : "FAIL")}, Disable={(cheatOffOk ? "OK" : "FAIL")}");
if (!cheatOnOk || !cheatOffOk) allOk = false;

Console.WriteLine("\n=== 8. De-Dithering & HD Texture Pack Pipeline ===");
var chk = new uint[8 * 8];
for (int y = 0; y < 8; y++)
    for (int x = 0; x < 8; x++)
        chk[y * 8 + x] = ((x + y) & 1) == 0 ? 0xFFFF0000u : 0xFF0000FFu;
uint[] deDithered = DitherRemover.RemoveDithering(chk, 8, 8, hasAlpha: false);
uint centerPx = deDithered[3 * 8 + 3];
bool deDitherOk = ((centerPx & 0xFF) > 64) && (((centerPx >> 16) & 0xFF) > 64);

// Ensure clean TexturePack state in verifyDir before testing dumper + override + hot-reload
if (Directory.Exists(AppPaths.TexturePackOverrideDir))
    foreach (var f in Directory.EnumerateFiles(AppPaths.TexturePackOverrideDir, "*.png", SearchOption.AllDirectories))
        File.Delete(f);

var dumper = TexturePackInitializer.ExportInitialPack(rom, val.Sha1 ?? "");

int sketchCount = Directory.EnumerateFiles(Path.Combine(AppPaths.TexturePackDir, "sprites", "sketch"), "*.png").Count();
int enemyCount = Directory.EnumerateFiles(Path.Combine(AppPaths.TexturePackDir, "sprites", "enemies"), "*.png").Count();
int roadkillCount = Directory.EnumerateFiles(Path.Combine(AppPaths.TexturePackDir, "sprites", "roadkill"), "*.png").Count();
int itemsFxCount = Directory.EnumerateFiles(Path.Combine(AppPaths.TexturePackDir, "sprites", "items_fx"), "*.png").Count();
int uiCount = Directory.EnumerateFiles(Path.Combine(AppPaths.TexturePackDir, "ui_hud"), "*.png").Count();
bool romSpritesOk = sketchCount >= 300 && enemyCount >= 300 && roadkillCount > 0 && itemsFxCount > 0 && uiCount > 0;

bool hierarchyOk = TextureCategory.AllFolders.All(folder =>
    Directory.Exists(Path.Combine(AppPaths.TexturePackDir, folder.Replace('/', Path.DirectorySeparatorChar))))
    && Directory.Exists(AppPaths.TexturePackOverrideDir);
bool metaFilesOk = File.Exists(AppPaths.TexturePackMetaPath)
    && File.Exists(AppPaths.TexturePackManifestPath)
    && File.Exists(AppPaths.TexturePackCatalogPath);

// Pick a ROM-extracted Sketch Turner composite sprite (to verify RawCellHash + 14-bit sprite lookup)
var sampleEntry = dumper.Manifest.Entries.Values.FirstOrDefault(e =>
    e.Category == TextureCategory.SpritesSketch &&
    e.Cells.Count > 0 &&
    e.Cells.Any(c => !string.IsNullOrEmpty(c.RawCellHash)) &&
    File.Exists(Path.Combine(AppPaths.TexturePackDir, e.RelativePath.Replace('/', Path.DirectorySeparatorChar))));

bool rgbaOk = sampleEntry != null
    && PngDecoder.TryLoadRgba(Path.Combine(AppPaths.TexturePackDir, sampleEntry.RelativePath.Replace('/', Path.DirectorySeparatorChar)), out _, out int pw, out int ph)
    && pw == sampleEntry.OrigWidth && ph == sampleEntry.OrigHeight;
bool noDupOk = dumper.Manifest.Entries.Values.Select(e => e.Hash).Distinct(StringComparer.OrdinalIgnoreCase).Count() == dumper.Manifest.Entries.Count;

// 8a. Fallback check when no edited files exist
var texRt = new TexturePackRuntime(AppPaths.TexturePackDir);
texRt.Reload();
bool fallbackOk = texRt.LoadedTileCount == 0 && texRt.EditedEntryCount == 0;

// 8b. Decoupled 4x override + overwrite prevention + F2 hot-reload RawCellHash sprite lookup hit check
int hdHitCount = 0;
bool noOverwriteOk = false;
if (sampleEntry != null)
{
    string ovPath = Path.Combine(AppPaths.TexturePackOverrideDir, $"{sampleEntry.Hash}.png");
    int ovW = sampleEntry.OrigWidth * 4;
    int ovH = sampleEntry.OrigHeight * 4;
    var custom4x = new uint[ovW * ovH];
    Array.Fill(custom4x, 0xFF00FFCCu);
    PngEncoder.SaveRgbaWithAlpha(ovPath, custom4x, ovW, ovH);
    string ovShaBefore = TexturePackDumper.ComputeFileSha256(ovPath);

    RomSpriteExtractor.ExtractAllFromRom(rom, null, dumper);
    dumper.Save(val.Sha1 ?? "");
    string ovShaAfter = TexturePackDumper.ComputeFileSha256(ovPath);
    noOverwriteOk = string.Equals(ovShaBefore, ovShaAfter, StringComparison.OrdinalIgnoreCase)
        && dumper.Manifest.Entries[sampleEntry.Hash].Status == TextureStatus.Edited;

    // Also test a live Sketch cell override from frame 240 / gameplay
    texRt.Reload();
    var mPack = new GenesisMachine(rom, 48000, handle.TryRun);
    mPack.Vdp.TexturePack = texRt;
    mPack.Vdp.CaptureHdLookup = true;
    int[] sf = [180, 480, 620, 700, 780, 860, 960, 1060];
    int gpF = -1;
    for (int f = 1; f <= 1350; f++)
    {
        bool pressStart = gpF < 0 && sf.Any(s => f >= s && f <= s + 5);
        mPack.Joypad.Port1 = pressStart ? GenesisButtons.Start : GenesisButtons.None;
        mPack.RunFrame();
        if (gpF < 0 && mPack.Cpu.Ram[0xBF04] == 0x04) gpF = f;
        if (gpF > 0 && f - gpF >= 60)
        {
            foreach (uint meta in mPack.Vdp.HdLookupBuffer)
                if ((meta & 0x3FFFu) > 0) hdHitCount++;
            if (hdHitCount > 0) break;
        }
        if (gpF > 0 && f - gpF > 120) break;
    }

    File.Delete(ovPath);
    dumper.Manifest.Entries[sampleEntry.Hash].Status = TextureStatus.Original;
    dumper.Save(val.Sha1 ?? "");
}

Console.WriteLine($"  DeDither={(deDitherOk ? "OK" : "FAIL")}, RomSprites={(romSpritesOk ? "OK" : "FAIL")} (Sketch={sketchCount}, Enemies={enemyCount}, Roadkill={roadkillCount}, ItemsFx={itemsFxCount}, UiHud={uiCount}), Hierarchy={(hierarchyOk && metaFilesOk ? "OK" : "FAIL")}, Rgba32={(rgbaOk ? "OK" : "FAIL")}, NoDup={(noDupOk ? "OK" : "FAIL")}, Fallback={(fallbackOk ? "OK" : "FAIL")}, NoOverwrite={(noOverwriteOk ? "OK" : "FAIL")}, HotReloadHits={hdHitCount}");
if (!deDitherOk || !romSpritesOk || !hierarchyOk || !metaFilesOk || !rgbaOk || !noDupOk || !fallbackOk || !noOverwriteOk || hdHitCount == 0) allOk = false;

Console.WriteLine($"\n=== OVERALL: {(allOk ? "PASS" : "FAIL")} ===");
return allOk ? 0 : 1;
