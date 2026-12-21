using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ComixRecomp.Core.Remaster;

namespace ComixRecomp.Core.TexturePack;

/// <summary>
/// Runtime manager for artist-edited HD texture packs (1x / 2x / 4x RGBA PNGs).
/// Only edited entries (modified relative to OriginalPngSha256, marked 'edited', or present in override/)
/// are uploaded to GPU atlas slots; unedited or missing textures fall back automatically to original VDP rendering.
/// </summary>
public sealed class TexturePackRuntime
{
    public const int AtlasTileSize = 32; // 4x (32x32) per 8x8 tile
    public const int AtlasGridCols = 256; // 256x256 grid -> 8192x8192 2D texture = 65,536 slots
    public const int MaxAtlasSlots = (AtlasGridCols * AtlasGridCols) - 1; // 65535

    private readonly string _packDir;
    private readonly Dictionary<ulong, ushort> _cellToSlot = new();
    private readonly Dictionary<ulong, ushort> _rawCellToSlot = new();
    private readonly ConcurrentQueue<(ushort Slot, byte[] Rgba32)> _pendingUploads = new();

    public int LoadedTileCount { get; private set; }
    public int EditedEntryCount { get; private set; }
    public int TotalManifestEntries { get; private set; }
    public int AtlasVersion { get; private set; }
    public bool NeedsGpuClear { get; set; }
    public bool HasPendingUploads => !_pendingUploads.IsEmpty;

    public TexturePackRuntime(string? packDir = null)
    {
        _packDir = packDir ?? AppPaths.TexturePackDir;
    }

    public bool TryGetSlot(ulong cellHash, out ushort slot)
        => _cellToSlot.TryGetValue(cellHash, out slot) || _rawCellToSlot.TryGetValue(cellHash, out slot);

    public bool TryGetSlot(ulong exactCellHash, ulong rawCellHash, out ushort slot)
        => _cellToSlot.TryGetValue(exactCellHash, out slot)
        || (rawCellHash != 0 && _rawCellToSlot.TryGetValue(rawCellHash, out slot));

    public bool TryDequeuePendingUpload(out (ushort Slot, byte[] Rgba32) item)
        => _pendingUploads.TryDequeue(out item);

    public void Reload()
    {
        while (_pendingUploads.TryDequeue(out _)) { }
        _cellToSlot.Clear();
        _rawCellToSlot.Clear();
        LoadedTileCount = 0;
        EditedEntryCount = 0;
        TotalManifestEntries = 0;
        AtlasVersion++;
        NeedsGpuClear = true;

        if (!Directory.Exists(_packDir))
            return;

        ushort nextSlot = 1;
        string overrideDir = Path.Combine(_packDir, "override");
        string manifestPath = Path.Combine(_packDir, "manifest.json");

        if (File.Exists(manifestPath))
        {
            TexturePackManifest? manifest = null;
            try
            {
                manifest = JsonSerializer.Deserialize<TexturePackManifest>(File.ReadAllText(manifestPath));
            }
            catch { }

            if (manifest?.Entries is not null)
            {
                TotalManifestEntries = manifest.Entries.Count;

                // Prioritize override/-backed entries first, then in-place edited entries
                var editedList = new List<(TexturePackEntry Entry, string Path, bool IsOverride)>();
                foreach (var entry in manifest.Entries.Values)
                {
                    string? editedPath = ResolveEditedPath(entry, overrideDir, out bool isOverride);
                    if (editedPath is not null)
                        editedList.Add((entry, editedPath, isOverride));
                }

                foreach (var item in editedList.OrderByDescending(x => x.IsOverride))
                {
                    if (nextSlot > MaxAtlasSlots) break;
                    if (!PngDecoder.TryLoadRgba(item.Path, out uint[] srcRgba, out int pngW, out int pngH))
                        continue;

                    EditedEntryCount++;
                    LoadCompositeCellsIntoAtlas(item.Entry, srcRgba, pngW, pngH, ref nextSlot);
                }
            }
        }

        // Also support standalone <16-hex-cell-hash>.png files dropped directly in override/
        if (Directory.Exists(overrideDir) && nextSlot <= MaxAtlasSlots)
        {
            foreach (string file in Directory.EnumerateFiles(overrideDir, "*.png", SearchOption.AllDirectories))
            {
                if (nextSlot > MaxAtlasSlots) break;
                string stem = Path.GetFileNameWithoutExtension(file);
                if (stem.Length != 16 || !ulong.TryParse(stem, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong cellHash))
                    continue;
                if (_cellToSlot.ContainsKey(cellHash) && _rawCellToSlot.ContainsKey(cellHash))
                    continue;

                if (!PngDecoder.TryLoadRgba(file, out uint[] srcRgba, out int pngW, out int pngH))
                    continue;

                EditedEntryCount++;
                byte[] tileRgba = ResampleCellTo32x32(srcRgba, pngW, 0, 0, pngW, pngH, hFlip: false, vFlip: false);
                ushort slot = nextSlot++;
                _cellToSlot[cellHash] = slot;
                _rawCellToSlot[cellHash] = slot;
                LoadedTileCount++;
                _pendingUploads.Enqueue((slot, tileRgba));
            }
        }
    }

    private string? ResolveEditedPath(TexturePackEntry entry, string overrideDir, out bool isOverride)
    {
        isOverride = false;
        if (Directory.Exists(overrideDir))
        {
            string byRel = Path.Combine(overrideDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(byRel)) { isOverride = true; return byRel; }

            string byHash = Path.Combine(overrideDir, $"{entry.Hash}.png");
            if (File.Exists(byHash)) { isOverride = true; return byHash; }
        }

        string mainPath = Path.Combine(_packDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(mainPath))
            return null;

        if (string.Equals(entry.Status, TextureStatus.Edited, StringComparison.OrdinalIgnoreCase))
            return mainPath;

        if (string.IsNullOrEmpty(entry.OriginalPngSha256))
            return null;

        string diskSha = TexturePackDumper.ComputeFileSha256(mainPath);
        return !string.Equals(diskSha, entry.OriginalPngSha256, StringComparison.OrdinalIgnoreCase)
            ? mainPath
            : null;
    }

    private void LoadCompositeCellsIntoAtlas(
        TexturePackEntry entry, uint[] srcRgba, int pngW, int pngH, ref ushort nextSlot)
    {
        if (entry.OrigWidth <= 0 || entry.OrigHeight <= 0 || entry.Cells.Count == 0)
            return;

        double scaleX = (double)pngW / entry.OrigWidth;
        double scaleY = (double)pngH / entry.OrigHeight;

        foreach (var cell in entry.Cells)
        {
            if (nextSlot > MaxAtlasSlots) break;

            bool hasExact = ulong.TryParse(cell.CellHash, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong cellHash);
            bool hasRaw = ulong.TryParse(cell.RawCellHash, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong rawHash);
            if (!hasExact && !hasRaw) continue;
            if ((!hasExact || _cellToSlot.ContainsKey(cellHash)) && (!hasRaw || _rawCellToSlot.ContainsKey(rawHash)))
                continue;

            int x0 = (int)Math.Round(cell.LocalX * scaleX);
            int y0 = (int)Math.Round(cell.LocalY * scaleY);
            int cw = Math.Max(1, (int)Math.Round(8 * scaleX));
            int ch = Math.Max(1, (int)Math.Round(8 * scaleY));

            byte[] tileBytes = ResampleCellTo32x32(srcRgba, pngW, x0, y0, cw, ch, cell.HFlip, cell.VFlip);
            ushort slot = nextSlot++;
            if (hasExact) _cellToSlot.TryAdd(cellHash, slot);
            if (hasRaw) _rawCellToSlot.TryAdd(rawHash, slot);
            LoadedTileCount++;
            _pendingUploads.Enqueue((slot, tileBytes));
        }
    }

    /// <summary>
    /// Slices an edited cell (1x=8x8, 2x=16x16, 4x=32x32, or custom scale) back into unflipped canonical
    /// 32x32 RGBA8 bytes for the GPU Texture2DArray atlas.
    /// </summary>
    private static byte[] ResampleCellTo32x32(
        uint[] srcRgba, int srcStride, int srcX0, int srcY0, int cellW, int cellH, bool hFlip, bool vFlip)
    {
        int srcH = srcRgba.Length / Math.Max(1, srcStride);
        var outBytes = new byte[AtlasTileSize * AtlasTileSize * 4];
        bool exact4x = cellW == AtlasTileSize && cellH == AtlasTileSize;

        for (int dy = 0; dy < AtlasTileSize; dy++)
        {
            int syUnflipped = exact4x ? dy : (int)((dy + 0.5) * cellH / AtlasTileSize);
            syUnflipped = Math.Clamp(syUnflipped, 0, Math.Max(0, cellH - 1));
            int localY = vFlip ? (cellH - 1 - syUnflipped) : syUnflipped;
            int srcY = Math.Clamp(srcY0 + localY, 0, Math.Max(0, srcH - 1));

            for (int dx = 0; dx < AtlasTileSize; dx++)
            {
                int sxUnflipped = exact4x ? dx : (int)((dx + 0.5) * cellW / AtlasTileSize);
                sxUnflipped = Math.Clamp(sxUnflipped, 0, Math.Max(0, cellW - 1));
                int localX = hFlip ? (cellW - 1 - sxUnflipped) : sxUnflipped;
                int srcX = Math.Clamp(srcX0 + localX, 0, Math.Max(0, srcStride - 1));

                uint c = srcRgba[srcY * srcStride + srcX];
                int o = (dy * AtlasTileSize + dx) * 4;
                outBytes[o + 0] = (byte)(c & 0xFF);
                outBytes[o + 1] = (byte)((c >> 8) & 0xFF);
                outBytes[o + 2] = (byte)((c >> 16) & 0xFF);
                outBytes[o + 3] = (byte)((c >> 24) & 0xFF);
            }
        }

        return outBytes;
    }
}
