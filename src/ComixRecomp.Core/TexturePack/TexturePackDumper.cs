using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ComixRecomp.Core.Remaster;
using ComixRecomp.Core.Video;

namespace ComixRecomp.Core.TexturePack;

/// <summary>
/// Extracts deduplicated 32-bit RGBA PNG assets from live VDP state into the artist-friendly
/// texture pack folder hierarchy, assembling composite sprite frames and background blocks
/// without overwriting any manually edited files or overrides.
/// </summary>
public sealed class TexturePackDumper
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _packDir;
    private readonly TexturePackManifest _manifest;
    private bool _dirty;

    public TexturePackManifest Manifest => _manifest;
    public int ExportedThisSession { get; private set; }
    public int PreservedEditedCount { get; private set; }

    public TexturePackDumper(string? packDir = null)
    {
        _packDir = packDir ?? AppPaths.TexturePackDir;
        EnsureHierarchy(_packDir);
        _manifest = LoadOrCreateManifest();
        RefreshDiskStatus();
    }

    public static void EnsureHierarchy(string packDir)
    {
        Directory.CreateDirectory(packDir);
        Directory.CreateDirectory(Path.Combine(packDir, "override"));
        foreach (string folder in TextureCategory.AllFolders)
            Directory.CreateDirectory(Path.Combine(packDir, folder.Replace('/', Path.DirectorySeparatorChar)));
    }

    public static ulong ComputeCanonicalRgbaHash(ReadOnlySpan<uint> rgba)
        => XxHash64.Compute(MemoryMarshal.AsBytes(rgba));

    public void RefreshDiskStatus()
    {
        string overrideDir = Path.Combine(_packDir, "override");
        foreach (var entry in _manifest.Entries.Values)
        {
            if (HasOverrideFile(overrideDir, entry))
            {
                entry.Status = TextureStatus.Edited;
                continue;
            }

            string fullPath = GetFullPath(entry.RelativePath);
            if (!File.Exists(fullPath))
                continue;

            string currentSha = ComputeFileSha256(fullPath);
            if (!string.IsNullOrEmpty(entry.OriginalPngSha256) &&
                !string.Equals(currentSha, entry.OriginalPngSha256, StringComparison.OrdinalIgnoreCase))
            {
                entry.Status = TextureStatus.Edited;
            }
        }
    }

    public int DumpFrame(Vdp vdp, byte[]? cpuRam = null, string origin = "VRAM/VDP", string episode = "", string page = "")
    {
        if (!vdp.DisplayEnabled)
            return 0;

        InferStageContext(cpuRam, ref episode, ref page, out bool inGameplay);
        int added = 0;

        added += DumpCompositeSprites(vdp, inGameplay, origin, episode, page);
        added += DumpBackgroundBlocks(vdp, inGameplay, origin, episode, page);

        if (added > 0)
            _dirty = true;

        return added;
    }

    public void Save(string romSha1 = "")
    {
        EnsureHierarchy(_packDir);
        RefreshDiskStatus();

        if (!string.IsNullOrEmpty(romSha1))
            _manifest.RomSha1 = romSha1;
        _manifest.GeneratedUtc = DateTime.UtcNow.ToString("O");

        var meta = new TexturePackMeta
        {
            Name = _manifest.PackName,
            Version = _manifest.Version,
            ExpectedScale = _manifest.ExpectedScale,
            SupportedScales = ["1x", "2x", "4x"],
            GeneratedUtc = _manifest.GeneratedUtc,
            RomSha1 = _manifest.RomSha1
        };

        File.WriteAllText(Path.Combine(_packDir, "pack.json"), JsonSerializer.Serialize(meta, JsonOpts));
        File.WriteAllText(Path.Combine(_packDir, "manifest.json"), JsonSerializer.Serialize(_manifest, JsonOpts));
        WriteCatalogCsv();
        _dirty = false;
    }

    public void SaveIfDirty(string romSha1 = "")
    {
        if (_dirty || !File.Exists(Path.Combine(_packDir, "pack.json")))
            Save(romSha1);
    }

    private sealed class SatPiece
    {
        public int X, Y, WCells, HCells, Prio, PalRow, BaseTile;
        public bool HFlip, VFlip, IsHud;
        public int Area => WCells * HCells;
    }

    private int DumpCompositeSprites(Vdp vdp, bool inGameplay, string origin, string episode, string page)
    {
        int satBase = (vdp.Regs[5] & (vdp.IsH40 ? 0x7E : 0x7F)) << 9;
        var pieces = new List<SatPiece>(80);
        int link = 0;

        for (int count = 0; count < 80; count++)
        {
            int addr = (satBase + link * 8) & 0xFFFF;
            if (addr + 7 >= vdp.Vram.Length) break;

            int yPos = ((vdp.Vram[addr] << 8) | vdp.Vram[addr + 1]) & 0x3FF;
            byte size = vdp.Vram[addr + 2];
            int nextLink = vdp.Vram[addr + 3] & 0x7F;
            ushort attr = (ushort)((vdp.Vram[addr + 4] << 8) | vdp.Vram[addr + 5]);
            int xPos = ((vdp.Vram[addr + 6] << 8) | vdp.Vram[addr + 7]) & 0x1FF;

            int wCells = ((size >> 2) & 3) + 1;
            int hCells = (size & 3) + 1;
            int sx = xPos - 128;
            int sy = yPos - 128;
            int wPx = wCells * 8;
            int hPx = hCells * 8;
            int prio = (attr >> 15) & 1;

            if (sx + wPx > 0 && sx < vdp.ViewportWidth && sy + hPx > 0 && sy < Vdp.ScreenHeight)
            {
                bool isHud = prio == 1 && sy < 52 && sx >= 200;
                pieces.Add(new SatPiece
                {
                    X = sx,
                    Y = sy,
                    WCells = wCells,
                    HCells = hCells,
                    Prio = prio,
                    PalRow = (attr >> 13) & 3,
                    BaseTile = attr & 0x7FF,
                    HFlip = (attr & 0x0800) != 0,
                    VFlip = (attr & 0x1000) != 0,
                    IsHud = isHud
                });
            }

            if (nextLink == 0 || nextLink >= 80) break;
            link = nextLink;
        }

        if (pieces.Count == 0)
            return 0;

        // Group adjacent/overlapping SAT entries of matching priority/HUD status into composite frames
        var used = new bool[pieces.Count];
        int added = 0;

        for (int i = 0; i < pieces.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;

            var group = new List<SatPiece> { pieces[i] };
            int minX = pieces[i].X;
            int minY = pieces[i].Y;
            int maxX = pieces[i].X + pieces[i].WCells * 8;
            int maxY = pieces[i].Y + pieces[i].HCells * 8;

            bool grew = true;
            while (grew)
            {
                grew = false;
                for (int j = 0; j < pieces.Count; j++)
                {
                    if (used[j]) continue;
                    var p = pieces[j];
                    if (p.Prio != pieces[i].Prio || p.IsHud != pieces[i].IsHud)
                        continue;

                    int px2 = p.X + p.WCells * 8;
                    int py2 = p.Y + p.HCells * 8;
                    if (p.X <= maxX + 2 && px2 >= minX - 2 && p.Y <= maxY + 2 && py2 >= minY - 2)
                    {
                        int nMinX = Math.Min(minX, p.X);
                        int nMinY = Math.Min(minY, p.Y);
                        int nMaxX = Math.Max(maxX, px2);
                        int nMaxY = Math.Max(maxY, py2);
                        if (nMaxX - nMinX <= 128 && nMaxY - nMinY <= 96)
                        {
                            used[j] = true;
                            group.Add(p);
                            minX = nMinX; minY = nMinY; maxX = nMaxX; maxY = nMaxY;
                            grew = true;
                        }
                    }
                }
            }

            int compW = maxX - minX;
            int compH = maxY - minY;
            if (compW <= 0 || compH <= 0) continue;

            // Canonical horizontal normalization before hashing: normalize facing right so left/right mirror duplicates collapse into one asset.
            int flippedArea = 0;
            int totalArea = 0;
            foreach (var g in group)
            {
                totalArea += g.Area;
                if (g.HFlip) flippedArea += g.Area;
            }
            bool rootHFlip = flippedArea * 2 > totalArea;

            var cells = new List<TextureCellRef>(totalArea);
            var rgba = new uint[compW * compH];

            foreach (var g in group)
            {
                for (int cy = 0; cy < g.HCells; cy++)
                {
                    int rawCy = g.VFlip ? g.HCells - 1 - cy : cy;
                    for (int cx = 0; cx < g.WCells; cx++)
                    {
                        int rawCx = g.HFlip ? g.WCells - 1 - cx : cx;
                        int tileIdx = (g.BaseTile + rawCx * g.HCells + rawCy) & 0x7FF;

                        int worldCellX = (g.X - minX) + cx * 8;
                        int worldCellY = (g.Y - minY) + cy * 8;
                        int localX = rootHFlip ? compW - 8 - worldCellX : worldCellX;
                        int localY = worldCellY;
                        bool cellHFlip = rootHFlip ? !g.HFlip : g.HFlip;
                        bool cellVFlip = g.VFlip;

                        string cellHash = Vdp.ComputeTileCellHash(vdp.Vram, tileIdx, vdp.Cram, g.PalRow).ToString("X16");
                        ulong rawHashVal = Vdp.ComputeRawTileHash(vdp.Vram, tileIdx, g.PalRow);
                        cells.Add(new TextureCellRef
                        {
                            CellHash = cellHash,
                            RawCellHash = rawHashVal != 0 ? rawHashVal.ToString("X16") : string.Empty,
                            LocalX = localX,
                            LocalY = localY,
                            HFlip = cellHFlip,
                            VFlip = cellVFlip
                        });

                        DrawTileIntoRgba(vdp, tileIdx, g.PalRow, cellHFlip, cellVFlip, rgba, compW, localX, localY, opaqueZero: false);
                    }
                }
            }

            // Skip completely empty transparent sprites
            bool anyOpaque = false;
            for (int k = 0; k < rgba.Length; k++)
            {
                if ((rgba[k] & 0xFF000000u) != 0) { anyOpaque = true; break; }
            }
            if (!anyOpaque) continue;

            string hash = ComputeCanonicalRgbaHash(rgba).ToString("X16");
            string category = ClassifySpriteCategory(group, rgba, compW, compH, minX, minY, inGameplay);
            string relPath = $"{category}/{hash}_{compW}x{compH}.png";

            int primaryPal = group[0].PalRow;
            string flags = group.Count > 1 ? "composite,sprite" : "sprite";
            if (group[0].IsHud) flags += ",hud";

            if (ExportEntryIfSafe(hash, relPath, category, compW, compH, rgba, origin, episode, page, primaryPal, flags, cells))
                added++;
        }

        return added;
    }

    private int DumpBackgroundBlocks(Vdp vdp, bool inGameplay, string origin, string episode, string page)
    {
        int nameSizeByte = vdp.Regs[16];
        int planeW = (nameSizeByte & 3) switch { 0 => 32, 1 => 64, 3 => 128, _ => 32 };
        int planeH = ((nameSizeByte >> 4) & 3) switch { 0 => 32, 1 => 64, 3 => 128, _ => 32 };

        int planeABase = (vdp.Regs[2] & 0x38) << 10;
        int planeBBase = (vdp.Regs[4] & 0x07) << 13;

        int hScrollBase = (vdp.Regs[13] & 0x3F) << 10;
        short hScrollA = hScrollBase + 1 < vdp.Vram.Length ? (short)((vdp.Vram[hScrollBase] << 8) | vdp.Vram[hScrollBase + 1]) : (short)0;
        short hScrollB = hScrollBase + 3 < vdp.Vram.Length ? (short)((vdp.Vram[hScrollBase + 2] << 8) | vdp.Vram[hScrollBase + 3]) : (short)0;
        short vScrollA = (short)(vdp.Vsram[0] & 0x3FF);
        short vScrollB = (short)(vdp.Vsram[1] & 0x3FF);

        int added = 0;
        added += DumpPlaneMetatiles(vdp, planeABase, planeW, planeH, -hScrollA, vScrollA, isPlaneA: true, inGameplay, origin, episode, page);
        added += DumpPlaneMetatiles(vdp, planeBBase, planeW, planeH, -hScrollB, vScrollB, isPlaneA: false, inGameplay, origin, episode, page);
        return added;
    }

    private int DumpPlaneMetatiles(
        Vdp vdp, int planeBase, int planeW, int planeH,
        int scrollX, int scrollY, bool isPlaneA, bool inGameplay,
        string origin, string episode, string page)
    {
        int tilesWide = vdp.ViewportWidth / 8;
        int tilesHigh = Vdp.ScreenHeight / 8;

        int startTileX = ((scrollX >> 3) % planeW + planeW) % planeW;
        int startTileY = ((scrollY >> 3) % planeH + planeH) % planeH;

        int blocksX = tilesWide / 4; // 10 for 320px (32x32 metatiles)
        int blocksY = tilesHigh / 4; // 7 for 224px (32x32 metatiles)
        int added = 0;

        string stageSubdir = !string.IsNullOrEmpty(episode)
            ? (!string.IsNullOrEmpty(page) ? $"{episode}_{page}" : episode)
            : (inGameplay ? "stage" : "intro");

        for (int by = 0; by < blocksY; by++)
        {
            for (int bx = 0; bx < blocksX; bx++)
            {
                const int blockW = 32;
                const int blockH = 32;
                var rgba = new uint[blockW * blockH];
                var cells = new List<TextureCellRef>(16);
                int primaryPal = 0;
                int whiteCount = 0;
                int darkCount = 0;
                int nonZeroCount = 0;

                for (int ty = 0; ty < 4; ty++)
                {
                    int row = (startTileY + by * 4 + ty) % planeH;
                    for (int tx = 0; tx < 4; tx++)
                    {
                        int col = (startTileX + bx * 4 + tx) % planeW;
                        int entryAddr = (planeBase + (row * planeW + col) * 2) & 0xFFFF;
                        if (entryAddr + 1 >= vdp.Vram.Length) continue;

                        ushort entry = (ushort)((vdp.Vram[entryAddr] << 8) | vdp.Vram[entryAddr + 1]);
                        int palRow = (entry >> 13) & 3;
                        bool vFlip = (entry & 0x1000) != 0;
                        bool hFlip = (entry & 0x0800) != 0;
                        int tileIdx = entry & 0x7FF;

                        if (tx == 0 && ty == 0) primaryPal = palRow;

                        string cellHash = Vdp.ComputeTileCellHash(vdp.Vram, tileIdx, vdp.Cram, palRow).ToString("X16");
                        ulong rawHashVal = Vdp.ComputeRawTileHash(vdp.Vram, tileIdx, palRow);
                        cells.Add(new TextureCellRef
                        {
                            CellHash = cellHash,
                            RawCellHash = rawHashVal != 0 ? rawHashVal.ToString("X16") : string.Empty,
                            LocalX = tx * 8,
                            LocalY = ty * 8,
                            HFlip = hFlip,
                            VFlip = vFlip
                        });

                        DrawTileIntoRgba(vdp, tileIdx, palRow, hFlip, vFlip, rgba, blockW, tx * 8, ty * 8, opaqueZero: false);
                    }
                }

                for (int k = 0; k < rgba.Length; k++)
                {
                    uint c = rgba[k];
                    if ((c & 0xFF000000u) == 0) continue;
                    nonZeroCount++;
                    byte r = (byte)(c & 0xFF);
                    byte g = (byte)((c >> 8) & 0xFF);
                    byte b = (byte)((c >> 16) & 0xFF);
                    if (r >= 210 && g >= 210 && b >= 210) whiteCount++;
                    else if (r <= 40 && g <= 40 && b <= 40) darkCount++;
                }

                if (nonZeroCount == 0) continue;

                // Top HUD strip or speech-bubble/border white+black UI frames go to ui_hud; scene tiles go to panels_bg
                bool looksLikeUiOrFrame = isPlaneA && (
                    (by == 0 && inGameplay) ||
                    (whiteCount + darkCount > nonZeroCount * 85 / 100 && whiteCount > 32));

                string hash = ComputeCanonicalRgbaHash(rgba).ToString("X16");
                string category = looksLikeUiOrFrame ? TextureCategory.UiHud : TextureCategory.PanelsBg;
                string relPath = looksLikeUiOrFrame
                    ? $"{TextureCategory.UiHud}/{hash}_32x32.png"
                    : $"{TextureCategory.PanelsBg}/{stageSubdir}/{hash}_32x32.png";

                string flags = isPlaneA ? "metatile,planeA" : "metatile,planeB";
                if (ExportEntryIfSafe(hash, relPath, category, blockW, blockH, rgba, origin, episode, page, primaryPal, flags, cells))
                    added++;
            }
        }

        return added;
    }

    public bool ExportCustomAsset(
        string hash,
        string relPath,
        string category,
        int width,
        int height,
        uint[] rgba,
        string origin,
        string episode,
        string page,
        int palRow,
        string flags,
        List<TextureCellRef> cells)
        => ExportEntryIfSafe(hash, relPath, category, width, height, rgba, origin, episode, page, palRow, flags, cells);

    private bool ExportEntryIfSafe(
        string hash,
        string relPath,
        string category,
        int width,
        int height,
        uint[] rgba,
        string origin,
        string episode,
        string page,
        int palRow,
        string flags,
        List<TextureCellRef> cells)
    {
        if (_manifest.Entries.TryGetValue(hash, out var existing))
        {
            string overrideDir = Path.Combine(_packDir, "override");
            if (existing.Status == TextureStatus.Edited || HasOverrideFile(overrideDir, existing))
            {
                PreservedEditedCount++;
                return false;
            }

            string existingPath = GetFullPath(existing.RelativePath);
            if (File.Exists(existingPath))
            {
                string diskSha = ComputeFileSha256(existingPath);
                if (!string.IsNullOrEmpty(existing.OriginalPngSha256) &&
                    !string.Equals(diskSha, existing.OriginalPngSha256, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Status = TextureStatus.Edited;
                    PreservedEditedCount++;
                    _dirty = true;
                    return false;
                }
                return false; // Already exported and unchanged
            }
        }

        string fullPath = GetFullPath(relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        // Overwrite protection even if manifest entry was missing
        string ovRel = Path.Combine(_packDir, "override", relPath.Replace('/', Path.DirectorySeparatorChar));
        string ovHash = Path.Combine(_packDir, "override", $"{hash}.png");
        if (File.Exists(ovRel) || File.Exists(ovHash))
        {
            _manifest.Entries[hash] = new TexturePackEntry
            {
                Hash = hash,
                RelativePath = relPath,
                Category = category,
                OrigWidth = width,
                OrigHeight = height,
                Origin = origin,
                Episode = episode,
                Page = page,
                PaletteRow = palRow,
                Flags = flags,
                Status = TextureStatus.Edited,
                OriginalPngSha256 = File.Exists(fullPath) ? ComputeFileSha256(fullPath) : string.Empty,
                Cells = cells
            };
            PreservedEditedCount++;
            _dirty = true;
            return false;
        }

        if (File.Exists(fullPath) &&
            PngDecoder.TryLoadRgba(fullPath, out _, out int diskW, out int diskH) &&
            (diskW != width || diskH != height))
        {
            // Artist resized this PNG outside manifest tracking: preserve it!
            _manifest.Entries[hash] = new TexturePackEntry
            {
                Hash = hash,
                RelativePath = relPath,
                Category = category,
                OrigWidth = width,
                OrigHeight = height,
                Origin = origin,
                Episode = episode,
                Page = page,
                PaletteRow = palRow,
                Flags = flags,
                Status = TextureStatus.Edited,
                OriginalPngSha256 = string.Empty,
                Cells = cells
            };
            PreservedEditedCount++;
            _dirty = true;
            return false;
        }

        PngEncoder.SaveRgbaWithAlpha(fullPath, rgba, width, height);
        string pngSha = ComputeFileSha256(fullPath);

        _manifest.Entries[hash] = new TexturePackEntry
        {
            Hash = hash,
            RelativePath = relPath,
            Category = category,
            OrigWidth = width,
            OrigHeight = height,
            Origin = origin,
            Episode = episode,
            Page = page,
            PaletteRow = palRow,
            Flags = flags,
            Status = TextureStatus.Original,
            OriginalPngSha256 = pngSha,
            Cells = cells
        };
        ExportedThisSession++;
        _dirty = true;
        return true;
    }

    private static string ClassifySpriteCategory(
        List<SatPiece> group, uint[] rgba, int w, int h, int minX, int minY, bool inGameplay)
    {
        if (group[0].IsHud)
            return TextureCategory.UiHud;

        int whitePixels = 0;
        int opaquePixels = 0;
        int bluePixels = 0;
        int warmRatPixels = 0;
        foreach (uint c in rgba)
        {
            if ((c & 0xFF000000u) == 0) continue;
            opaquePixels++;
            byte r = (byte)(c & 0xFF);
            byte g = (byte)((c >> 8) & 0xFF);
            byte b = (byte)((c >> 16) & 0xFF);
            if (r >= 216 && g >= 216 && b >= 216) whitePixels++;
            if (b > r + 40 && b > 100) bluePixels++;
            if (r > 130 && g >= 60 && g <= 160 && b < 80) warmRatPixels++;
        }

        // Speech bubbles / crisp comic balloons & onomatopoeia text
        if (opaquePixels > 0 && whitePixels > opaquePixels * 45 / 100 && w >= 24 && h <= 40)
            return TextureCategory.UiHud;

        if (!inGameplay)
            return minY < 180 ? TextureCategory.UiHud : TextureCategory.Uncategorized;

        if (w <= 24 && h <= 24)
        {
            if (warmRatPixels > opaquePixels / 4)
                return TextureCategory.SpritesRoadkill;
            return TextureCategory.SpritesItemsFx;
        }

        int palRow = group[0].PalRow;
        if (palRow == 0 || (palRow == 1 && bluePixels > opaquePixels / 8))
            return TextureCategory.SpritesSketch;

        if (w >= 16 && h >= 16)
            return TextureCategory.SpritesEnemies;

        return TextureCategory.Uncategorized;
    }

    private static void DrawTileIntoRgba(
        Vdp vdp, int tileIdx, int palRow, bool hFlip, bool vFlip,
        uint[] dst, int dstStride, int dstX, int dstY, bool opaqueZero)
    {
        int tileBase = (tileIdx & 0x7FF) * 32;
        int palBase = (palRow & 3) * 16;

        for (int py = 0; py < 8; py++)
        {
            int sy = vFlip ? 7 - py : py;
            int rowBase = tileBase + sy * 4;
            int outY = dstY + py;
            if ((uint)outY >= (uint)(dst.Length / dstStride)) continue;

            for (int px = 0; px < 8; px++)
            {
                int sx = hFlip ? 7 - px : px;
                int addr = (rowBase + (sx >> 1)) & 0xFFFF;
                byte b = vdp.Vram[addr];
                int colorIdx = (sx & 1) == 0 ? (b >> 4) & 0xF : b & 0xF;

                if (colorIdx == 0 && !opaqueZero)
                    continue;

                ushort cram = vdp.Cram[(palBase + colorIdx) & 63];
                byte r8 = ExpandCram((cram >> 1) & 7);
                byte g8 = ExpandCram((cram >> 5) & 7);
                byte b8 = ExpandCram((cram >> 9) & 7);
                byte a8 = 255;

                int outX = dstX + px;
                if ((uint)outX < (uint)dstStride)
                    dst[outY * dstStride + outX] = (uint)(r8 | (g8 << 8) | (b8 << 16) | (a8 << 24));
            }
        }
    }

    private static byte ExpandCram(int c3) => (byte)((c3 << 5) | (c3 << 2) | (c3 >> 1));

    private static void InferStageContext(byte[]? ram, ref string episode, ref string page, out bool inGameplay)
    {
        inGameplay = false;
        if (ram is null || ram.Length < 0x10000)
            return;

        // Comix Zone RAM: HP is stored at $FFFFBF04 (word in 0x0001..0x0600 during live gameplay)
        int hp = (ram[0xBF04] << 8) | ram[0xBF05];
        inGameplay = hp > 0 && hp <= 0x0600;
        if (!inGameplay)
        {
            if (string.IsNullOrEmpty(episode)) episode = "intro";
            if (string.IsNullOrEmpty(page)) page = "menu";
            return;
        }

        if (string.IsNullOrEmpty(episode))
        {
            int epVal = ram[0xBFA2]; // stage index when non-zero, fallback ep1
            int epNum = (epVal is >= 1 and <= 3) ? epVal : 1;
            episode = $"ep{epNum}";
        }
        if (string.IsNullOrEmpty(page))
        {
            int pgVal = ram[0xBFA3];
            int pgNum = (pgVal is >= 1 and <= 6) ? pgVal : 1;
            page = $"p{pgNum}";
        }
    }

    private TexturePackManifest LoadOrCreateManifest()
    {
        string path = Path.Combine(_packDir, "manifest.json");
        if (File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<TexturePackManifest>(File.ReadAllText(path));
                if (loaded is not null)
                    return loaded;
            }
            catch { }
        }
        return new TexturePackManifest();
    }

    private void WriteCatalogCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("hash,status,category,relative_path,orig_w,orig_h,origin,episode,page,palette_row,flags");
        foreach (var e in _manifest.Entries.Values.OrderBy(x => x.Category, StringComparer.Ordinal).ThenBy(x => x.Hash, StringComparer.Ordinal))
        {
            sb.Append(CsvEscape(e.Hash)).Append(',')
              .Append(CsvEscape(e.Status)).Append(',')
              .Append(CsvEscape(e.Category)).Append(',')
              .Append(CsvEscape(e.RelativePath)).Append(',')
              .Append(e.OrigWidth.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(e.OrigHeight.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(CsvEscape(e.Origin)).Append(',')
              .Append(CsvEscape(e.Episode)).Append(',')
              .Append(CsvEscape(e.Page)).Append(',')
              .Append(e.PaletteRow.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(CsvEscape(e.Flags)).AppendLine();
        }
        File.WriteAllText(Path.Combine(_packDir, "catalog.csv"), sb.ToString());
    }

    private static string CsvEscape(string s)
        => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

    private string GetFullPath(string relativePath)
        => Path.Combine(_packDir, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public static bool HasOverrideFile(string overrideDir, TexturePackEntry entry)
    {
        string byRel = Path.Combine(overrideDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(byRel)) return true;
        string byHash = Path.Combine(overrideDir, $"{entry.Hash}.png");
        return File.Exists(byHash);
    }

    public static string ComputeFileSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
