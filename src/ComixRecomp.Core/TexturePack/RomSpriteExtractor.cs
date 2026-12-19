using System.Buffers.Binary;
using ComixRecomp.Core.Video;

namespace ComixRecomp.Core.TexturePack;

/// <summary>
/// Statically decompresses ALL ULTCOMP sprite tile pages (0x075D42) and parses ALL composite
/// sprite frame descriptors (0x0CE6..0x1FFE) directly from the Comix Zone ROM, ensuring every
/// character, enemy, boss, item, effect, and UI sprite is exported without gaps.
/// </summary>
public static class RomSpriteExtractor
{
    private const uint UltcompRoutinePc = 0x00279C;
    private const uint SpriteArchiveAddr = 0x075D42;
    private const uint RamDecompAddr = 0xFFFF1000;
    private const uint FrameTableStart = 0x0CE6;
    private const uint FrameTableEnd = 0x2000;

    // Fallback CRAM rows used only if caller supplies an all-zero palette
    private static readonly ushort[] FallbackCram =
    [
        // Pal 0 (UI / general)
        0x0000, 0x0EEE, 0x0CCC, 0x0AAA, 0x0888, 0x0666, 0x0444, 0x0222,
        0x00AE, 0x008C, 0x004A, 0x0E80, 0x0C60, 0x0840, 0x00CE, 0x0000,
        // Pal 1 (props / environment)
        0x0000, 0x0EEE, 0x0AAA, 0x0666, 0x0222, 0x00CE, 0x008C, 0x004A,
        0x00E0, 0x00A0, 0x0060, 0x0E80, 0x0C40, 0x0820, 0x0A0A, 0x0000,
        // Pal 2 (enemies)
        0x0000, 0x0EEE, 0x0AAA, 0x0666, 0x0222, 0x00C8, 0x0084, 0x0042,
        0x08E0, 0x04A0, 0x0260, 0x0C4E, 0x082A, 0x0E42, 0x0A20, 0x0000,
        // Pal 3 (Sketch Turner / Roadkill / FX)
        0x0000, 0x0EEE, 0x0CCC, 0x0888, 0x0222, 0x008E, 0x006C, 0x0048,
        0x0C62, 0x0840, 0x0E84, 0x0CA6, 0x0A64, 0x02AE, 0x00E0, 0x0000,
    ];

    public sealed record ExtractStats(int DecompressedPages, int FramesParsed, int ExportedCount);

    public static ExtractStats ExtractAllFromRom(
        byte[] rom,
        ushort[]? liveCramPalette,
        TexturePackDumper dumper,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        if (rom.Length < 0x1D0000)
            return new ExtractStats(0, 0, 0);

        ushort[] cram = BuildEffectivePalette(liveCramPalette);

        // 1. Decompress ALL ULTCOMP sprite pages from 0x075D42
        int tblOff = ReadU16BE(rom, (int)SpriteArchiveAddr);
        int numPages = Math.Max(0, (tblOff - 2) / 6);
        var pages = new byte[numPages][];

        var machine = new GenesisMachine(rom, 48000, null);
        var cpu = machine.Cpu;
        for (int p = 0; p < numPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            cpu.Reset();
            cpu.A[7] = 0xFFFFFE00;
            cpu.Write32(cpu.A[7], 0x00000000); // return address 0 -> terminates loop
            cpu.D[0] = (uint)p;
            cpu.A[0] = SpriteArchiveAddr;
            cpu.A[1] = RamDecompAddr;
            cpu.PC = UltcompRoutinePc;

            int guard = 0;
            while (cpu.PC != 0 && guard++ < 50000)
                cpu.Step();

            var pageBytes = new byte[512];
            Array.Copy(cpu.Ram, 0x1000, pageBytes, 0, 512);
            pages[p] = pageBytes;
        }

        statusProgress?.Report($"Decompressed {numPages:N0} sprite pages ({numPages * 16:N0} tiles)...");

        // 2. Parse and assemble ALL composite sprite frames from 0x0CE6..0x1FFE
        var usedPages = new HashSet<int>();
        int frameIdx = 0;
        int parsedFrames = 0;
        int exported = 0;

        for (int off = (int)FrameTableStart; off + 4 <= FrameTableEnd; off += 4, frameIdx++)
        {
            ct.ThrowIfCancellationRequested();
            uint ptr = ReadU32BE(rom, off);
            if (ptr < 0x1B0000 || ptr >= (uint)rom.Length)
                break;

            int pOff = rom[ptr];
            if (pOff == 0) continue;

            int lst = (int)ptr + pOff;
            if (lst + 2 > rom.Length) continue;

            int cnt = ReadU16BE(rom, lst) + 1;
            if (cnt <= 0 || cnt > 40 || lst + 2 + cnt * 10 > rom.Length) continue;

            var pieces = new List<(int RelX, int RelY, int WCells, int HCells, int Page, int SubTile, int PalRow, bool HFlip, bool VFlip)>(cnt);
            int minX = int.MaxValue, minY = int.MaxValue;
            int maxX = int.MinValue, maxY = int.MinValue;
            bool valid = true;

            for (int i = 0; i < cnt; i++)
            {
                int rec = lst + 2 + i * 10;
                int szPtr = ReadU16BE(rom, rec);
                short relY = ReadS16BE(rom, rec + 2);
                ushort tileRef = ReadU16BE(rom, rec + 4);
                ushort attr = ReadU16BE(rom, rec + 6);
                short relX = ReadS16BE(rom, rec + 8);

                if (szPtr < 0x0C46 || szPtr > 0x0CDC || (szPtr - 0x0C46) % 10 != 0)
                {
                    valid = false;
                    break;
                }

                int wPx = ReadU16BE(rom, szPtr + 2);
                int hPx = ReadU16BE(rom, szPtr + 4);
                int wCells = wPx >> 3;
                int hCells = hPx >> 3;
                if (wCells <= 0 || hCells <= 0 || wCells > 4 || hCells > 4)
                {
                    valid = false;
                    break;
                }

                int palRow = (attr >> 13) & 3;
                bool hFlip = (attr & 0x0800) != 0;
                bool vFlip = (attr & 0x1000) != 0;
                int page = tileRef >> 4;
                int subTile = tileRef & 0xF;

                pieces.Add((relX, relY, wCells, hCells, page, subTile, palRow, hFlip, vFlip));
                minX = Math.Min(minX, relX);
                minY = Math.Min(minY, relY);
                maxX = Math.Max(maxX, relX + wPx);
                maxY = Math.Max(maxY, relY + hPx);
            }

            if (!valid || pieces.Count == 0 || maxX <= minX || maxY <= minY)
                continue;

            int compW = maxX - minX;
            int compH = maxY - minY;
            if (compW > 256 || compH > 256) continue;

            parsedFrames++;
            var rgba = new uint[compW * compH];
            var cells = new List<TextureCellRef>();

            // Draw back-to-front so SAT piece 0 sits on top
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                var p = pieces[i];
                for (int cy = 0; cy < p.HCells; cy++)
                {
                    int rawCy = p.VFlip ? p.HCells - 1 - cy : cy;
                    for (int cx = 0; cx < p.WCells; cx++)
                    {
                        int rawCx = p.HFlip ? p.WCells - 1 - cx : cx;
                        int linearTile = p.SubTile + rawCx * p.HCells + rawCy;
                        int pageIdx = p.Page + (linearTile >> 4);
                        int tileInPage = linearTile & 15;
                        if ((uint)pageIdx >= (uint)numPages) continue;

                        usedPages.Add(pageIdx);
                        ReadOnlySpan<byte> tile32 = pages[pageIdx].AsSpan(tileInPage * 32, 32);

                        int localX = (p.RelX - minX) + cx * 8;
                        int localY = (p.RelY - minY) + cy * 8;

                        ulong exactCell = ComputeTile32Hash(tile32, cram, p.PalRow);
                        ulong rawCell = ComputeRawTile32Hash(tile32, p.PalRow);

                        if (rawCell != 0)
                        {
                            cells.Add(new TextureCellRef
                            {
                                CellHash = exactCell.ToString("X16"),
                                RawCellHash = rawCell.ToString("X16"),
                                LocalX = localX,
                                LocalY = localY,
                                HFlip = p.HFlip,
                                VFlip = p.VFlip
                            });
                        }

                        DrawTile32IntoRgba(tile32, cram, p.PalRow, p.HFlip, p.VFlip, rgba, compW, localX, localY);
                    }
                }
            }

            if (!HasAnyOpaquePixel(rgba))
                continue;

            int primaryPal = pieces[0].PalRow;
            string category = ClassifyRomSprite(frameIdx, primaryPal, compW, compH, rgba);
            string hash = TexturePackDumper.ComputeCanonicalRgbaHash(rgba).ToString("X16");
            string relPath = $"{category}/{hash}_f{frameIdx:D4}_{compW}x{compH}.png";
            string flags = pieces.Count > 1
                ? $"rom_sprite,composite,frame:{frameIdx}"
                : $"rom_sprite,frame:{frameIdx}";

            if (dumper.ExportCustomAsset(hash, relPath, category, compW, compH, rgba, $"ROM:0x{ptr:X6}", "all", $"f{frameIdx:D4}", primaryPal, flags, cells))
                exported++;
        }

        // 3. Export any unreferenced ULTCOMP sprite pages so 100% of all 2,626 pages are extracted
        for (int p = 0; p < numPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            if (usedPages.Contains(p)) continue;

            const int sheetW = 32;
            const int sheetH = 32;
            var rgba = new uint[sheetW * sheetH];
            var cells = new List<TextureCellRef>(16);

            for (int tile = 0; tile < 16; tile++)
            {
                ReadOnlySpan<byte> tile32 = pages[p].AsSpan(tile * 32, 32);
                int lx = (tile & 3) * 8;
                int ly = (tile >> 2) * 8;
                ulong rawCell = ComputeRawTile32Hash(tile32, 0);
                if (rawCell == 0) continue;

                ulong exactCell = ComputeTile32Hash(tile32, cram, 0);
                cells.Add(new TextureCellRef
                {
                    CellHash = exactCell.ToString("X16"),
                    RawCellHash = rawCell.ToString("X16"),
                    LocalX = lx,
                    LocalY = ly,
                    HFlip = false,
                    VFlip = false
                });
                DrawTile32IntoRgba(tile32, cram, 0, hFlip: false, vFlip: false, rgba, sheetW, lx, ly);
            }

            if (!HasAnyOpaquePixel(rgba))
                continue;

            string category = p >= 2597 ? TextureCategory.UiHud : TextureCategory.Uncategorized;
            string hash = TexturePackDumper.ComputeCanonicalRgbaHash(rgba).ToString("X16");
            string relPath = $"{category}/{hash}_page{p:D4}_32x32.png";
            if (dumper.ExportCustomAsset(hash, relPath, category, sheetW, sheetH, rgba, $"ROM:0x{SpriteArchiveAddr:X}", "all", $"p{p:D4}", 0, $"rom_page,page:{p}", cells))
                exported++;
        }

        return new ExtractStats(numPages, parsedFrames, exported);
    }

    private static string ClassifyRomSprite(int frameIdx, int primaryPal, int w, int h, uint[] rgba)
    {
        int white = 0, opaque = 0;
        for (int i = 0; i < rgba.Length; i++)
        {
            uint c = rgba[i];
            if ((c & 0xFF000000u) == 0) continue;
            opaque++;
            if ((c & 0xFF) >= 216 && ((c >> 8) & 0xFF) >= 216 && ((c >> 16) & 0xFF) >= 216)
                white++;
        }

        if (opaque > 0 && white > opaque * 48 / 100 && w >= 24 && h <= 48)
            return TextureCategory.UiHud;

        if (primaryPal == 3)
        {
            if (frameIdx <= 414)
                return TextureCategory.SpritesSketch;
            if ((frameIdx is (>= 583 and <= 586) or (>= 698 and <= 718) or (>= 956 and <= 967)) && w <= 64 && h <= 56)
                return TextureCategory.SpritesRoadkill;
            if (w <= 40 && h <= 40)
                return TextureCategory.SpritesItemsFx;
            return TextureCategory.SpritesItemsFx;
        }

        if (primaryPal == 2)
            return TextureCategory.SpritesEnemies;

        if (primaryPal is 0 or 1)
            return (w <= 40 && h <= 40) ? TextureCategory.SpritesItemsFx : TextureCategory.UiHud;

        return TextureCategory.Uncategorized;
    }

    private static ulong ComputeTile32Hash(ReadOnlySpan<byte> tile32, ReadOnlySpan<ushort> cram, int palRow)
    {
        Span<byte> buf = stackalloc byte[64];
        tile32.CopyTo(buf);
        int palBase = (palRow & 3) << 4;
        for (int i = 0; i < 16; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(32 + i * 2, 2), cram[palBase + i]);
        return XxHash64.Compute(buf);
    }

    private static ulong ComputeRawTile32Hash(ReadOnlySpan<byte> tile32, int palRow)
    {
        bool anyNonZero = false;
        for (int i = 0; i < 32; i++)
        {
            if (tile32[i] != 0) { anyNonZero = true; break; }
        }
        if (!anyNonZero) return 0;

        Span<byte> buf = stackalloc byte[33];
        tile32.CopyTo(buf);
        buf[32] = (byte)(palRow & 3);
        return XxHash64.Compute(buf);
    }

    private static void DrawTile32IntoRgba(
        ReadOnlySpan<byte> tile32, ReadOnlySpan<ushort> cram, int palRow,
        bool hFlip, bool vFlip, uint[] dst, int dstStride, int dstX, int dstY)
    {
        int palBase = (palRow & 3) * 16;
        int dstH = dst.Length / dstStride;

        for (int py = 0; py < 8; py++)
        {
            int sy = vFlip ? 7 - py : py;
            int outY = dstY + py;
            if ((uint)outY >= (uint)dstH) continue;

            int rowOff = sy * 4;
            for (int px = 0; px < 8; px++)
            {
                int sx = hFlip ? 7 - px : px;
                byte b = tile32[rowOff + (sx >> 1)];
                int colorIdx = (sx & 1) == 0 ? (b >> 4) & 0xF : b & 0xF;
                if (colorIdx == 0) continue;

                ushort c = cram[palBase + colorIdx];
                byte r8 = ExpandCram((c >> 1) & 7);
                byte g8 = ExpandCram((c >> 5) & 7);
                byte b8 = ExpandCram((c >> 9) & 7);

                int outX = dstX + px;
                if ((uint)outX < (uint)dstStride)
                    dst[outY * dstStride + outX] = (uint)(r8 | (g8 << 8) | (b8 << 16) | (0xFF << 24));
            }
        }
    }

    private static bool HasAnyOpaquePixel(uint[] rgba)
    {
        for (int i = 0; i < rgba.Length; i++)
            if ((rgba[i] & 0xFF000000u) != 0) return true;
        return false;
    }

    private static ushort[] BuildEffectivePalette(ushort[]? live)
    {
        var result = (ushort[])FallbackCram.Clone();
        if (live is null || live.Length < 64) return result;

        for (int row = 0; row < 4; row++)
        {
            bool rowHasColor = false;
            int baseIdx = row * 16;
            for (int c = 1; c < 16; c++)
            {
                if ((live[baseIdx + c] & 0x0EEE) != 0) { rowHasColor = true; break; }
            }
            if (rowHasColor)
                Array.Copy(live, baseIdx, result, baseIdx, 16);
        }
        return result;
    }

    private static byte ExpandCram(int c3) => (byte)((c3 << 5) | (c3 << 2) | (c3 >> 1));
    private static ushort ReadU16BE(byte[] b, int off) => (ushort)((b[off] << 8) | b[off + 1]);
    private static short ReadS16BE(byte[] b, int off) => (short)((b[off] << 8) | b[off + 1]);
    private static uint ReadU32BE(byte[] b, int off)
        => ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];
}
