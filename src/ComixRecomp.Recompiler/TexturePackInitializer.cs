using System.Security.Cryptography;
using ComixRecomp.Core;
using ComixRecomp.Core.Input;
using ComixRecomp.Core.TexturePack;

namespace ComixRecomp.Recompiler;

/// <summary>
/// Exports an artist-friendly Texture Pack skeleton (pack.json, manifest.json, catalog.csv,
/// folder hierarchy, intro/gameplay UI & panels, plus ALL 1,221 composite sprites and all
/// 2,626 ULTCOMP sprite pages statically extracted from the ROM).
/// Existing manually edited files and override/ contents are strictly preserved.
/// </summary>
public static class TexturePackInitializer
{
    public static TexturePackDumper ExportInitialPack(
        byte[] rom,
        string? romSha1 = null,
        IProgress<RecompProgress>? progress = null,
        CancellationToken ct = default)
    {
        AppPaths.EnsureAll();
        string sha1 = string.IsNullOrEmpty(romSha1)
            ? Convert.ToHexString(SHA1.HashData(rom))
            : romSha1;

        var dumper = new TexturePackDumper(AppPaths.TexturePackDir);
        progress?.Report(new("Texture Pack", 0.72, "Booting gameplay palette & extracting panels..."));

        ushort[]? liveGameplayCram = null;

        using var handle = RecompiledAssemblyHandle.TryLoad(AppPaths.RecompAssemblyPath);
        if (handle is not null)
        {
            var machine = new GenesisMachine(rom, 48000, handle.TryRun);
            int[] startFrames = [180, 480, 620, 700, 780, 860, 960, 1060];
            int gpStart = -1;
            const int maxFrames = 1400;

            for (int f = 1; f <= maxFrames; f++)
            {
                ct.ThrowIfCancellationRequested();

                GenesisButtons btn = GenesisButtons.None;
                if (gpStart < 0)
                {
                    for (int i = 0; i < startFrames.Length; i++)
                    {
                        if (f >= startFrames[i] && f <= startFrames[i] + 5)
                        {
                            btn |= GenesisButtons.Start;
                            break;
                        }
                    }
                }
                else
                {
                    int elapsed = f - gpStart;
                    if (elapsed is >= 10 and <= 40) btn |= GenesisButtons.Right;
                    if (elapsed is >= 45 and <= 55) btn |= GenesisButtons.B;
                }

                machine.Joypad.Port1 = btn;
                machine.RunFrame();

                if (gpStart < 0 && machine.Cpu.Ram[0xBF04] == 0x04)
                    gpStart = f;

                if (f % 60 == 0 || (gpStart > 0 && (f - gpStart) is 10 or 45 or 80))
                    dumper.DumpFrame(machine.Vdp, machine.Cpu.Ram, origin: "VRAM/VDP");

                if (gpStart > 0 && f - gpStart >= 85)
                {
                    liveGameplayCram = (ushort[])machine.Vdp.Cram.Clone();
                    break;
                }
            }

            liveGameplayCram ??= (ushort[])machine.Vdp.Cram.Clone();
        }

        progress?.Report(new("Texture Pack", 0.84, "Decompressing & assembling ALL ROM sprites..."));
        var statusProg = new Progress<string>(msg => progress?.Report(new("Texture Pack", 0.90, msg)));
        var stats = RomSpriteExtractor.ExtractAllFromRom(rom, liveGameplayCram, dumper, statusProg, ct);

        dumper.Save(sha1);
        progress?.Report(new("Texture Pack", 0.97,
            $"Texture Pack ready: {dumper.Manifest.Entries.Count:N0} assets ({stats.FramesParsed:N0} ROM sprite frames, {dumper.PreservedEditedCount} edited preserved)."));
        return dumper;
    }
}
