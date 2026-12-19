namespace ComixRecomp.Core.TexturePack;

public static class TextureCategory
{
    public const string SpritesSketch = "sprites/sketch";
    public const string SpritesRoadkill = "sprites/roadkill";
    public const string SpritesEnemies = "sprites/enemies";
    public const string SpritesItemsFx = "sprites/items_fx";
    public const string PanelsBg = "panels_bg";
    public const string UiHud = "ui_hud";
    public const string Uncategorized = "uncategorized";

    public static readonly string[] AllFolders =
    [
        SpritesSketch,
        SpritesRoadkill,
        SpritesEnemies,
        SpritesItemsFx,
        PanelsBg,
        UiHud,
        Uncategorized
    ];
}

public static class TextureStatus
{
    public const string Original = "original";
    public const string Edited = "edited";
}

public sealed class TexturePackMeta
{
    public string Name { get; set; } = "Comix Sharp HD Texture Pack";
    public string Version { get; set; } = "1.0.0";
    public string ExpectedScale { get; set; } = "4x";
    public string[] SupportedScales { get; set; } = ["1x", "2x", "4x"];
    public string GeneratedUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public string RomSha1 { get; set; } = string.Empty;
}

public sealed class TextureCellRef
{
    public string CellHash { get; set; } = string.Empty;
    public string RawCellHash { get; set; } = string.Empty;
    public int LocalX { get; set; }
    public int LocalY { get; set; }
    public bool HFlip { get; set; }
    public bool VFlip { get; set; }
}

public sealed class TexturePackEntry
{
    public string Hash { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Category { get; set; } = TextureCategory.Uncategorized;
    public int OrigWidth { get; set; }
    public int OrigHeight { get; set; }
    public string Origin { get; set; } = "VRAM/VDP";
    public string Episode { get; set; } = "";
    public string Page { get; set; } = "";
    public int PaletteRow { get; set; }
    public string Flags { get; set; } = "";
    public string Status { get; set; } = TextureStatus.Original;
    public string OriginalPngSha256 { get; set; } = string.Empty;
    public List<TextureCellRef> Cells { get; set; } = new();
}

public sealed class TexturePackManifest
{
    public string PackName { get; set; } = "Comix Sharp HD Texture Pack";
    public string Version { get; set; } = "1.0.0";
    public string ExpectedScale { get; set; } = "4x";
    public string GeneratedUtc { get; set; } = DateTime.UtcNow.ToString("O");
    public string RomSha1 { get; set; } = string.Empty;
    public Dictionary<string, TexturePackEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
