# COMIX SHARP — TEXTURE PACK

> **Notice:** This project does **not** include any ROMs, sprites, backgrounds, textures, palettes, or other copyrighted game assets. Every graphic inside `data/texturepack/` is extracted **locally** from the **Comix Zone (USA)** ROM supplied by the player. Modifying, upscaling, or redrawing those assets is completely **optional** and up to each user.


## Optional by Design (Works With or Without Edits)

Whether you edit zero files, replace a single sprite, or remaster the entire game, **COMIX SHARP runs normally without errors, crashes, or launch blocks**:

- **Automatic Fallback:** If a texture file is missing, unedited, or fails to decode, the renderer silently falls back to the original Mega Drive / Genesis VDP graphics.

- **Edited-Only GPU Loading:** At runtime, `TexturePackRuntime` only uploads **modified** textures (files placed in `override/`, flagged as `edited`, or differing from their original SHA-256 checksum). Unedited dumped PNGs consume zero GPU atlas slots.

- **Decoupled Scale (`1x` / `2x` / `4x`):** You can paint or upscale assets at `2x`, `4x`, or even higher resolution. The OpenGL renderer packs edited `8×8` cells into a **`4096×4096` 2D RGBA8 atlas** (`128×128` grid of `32×32` tile slots — up to **16,383** simultaneous edited tile slots) while keeping gameplay logic, physics, hitboxes, and collisions 100% identical to the original hardware.


## How the Dump / Extraction Process Works

COMIX SHARP extracts graphics in two complementary ways, both writing **32-bit RGBA PNG** files with real alpha transparency:

### 1. Automatic Initial Extraction (On First ROM Setup / `--prepare`)

When you first provide your ROM (or click **Settings → Export / Refresh Pack**), `TexturePackInitializer` runs automatically:

1. **Live Palette & Panel Pass:** Boots the recompiled game headlessly through the intro, title screen, and Episode 1 Page 1 opening so live CRAM palettes, menus, HUD elements, and initial `32×32` background metatiles are captured accurately.

2. **Complete Static ROM Sprite Extraction (`RomSpriteExtractor`):**

   - Statically runs the game's original **ULTCOMP** decompressor (`0x00279C`) against the sprite archive at **`0x075D42`**, decompressing all **2,626 sprite tile pages** (**42,016 `8×8` tiles**).

   - Parses all **1,221 composite sprite frame descriptors** from the ROM pointer table (`0x0CE6..0x1FFE`), assembling multi-piece hardware sprites into **complete character frames** (rather than loose `8×8` tiles) so artists can ink and paint without seams.

   - Exports any remaining unreferenced sprite pages as `32×32` sheets so no ROM sprite data is left behind.

3. **Metadata Generation:** Saves `pack.json`, `manifest.json`, and `catalog.csv`.

### 2. Live In-Game Frame Dump (`F3`)

Because some background panels and stage-specific VRAM layouts only appear as you progress through the comic pages, press **`F3`** at any time during gameplay to dump the current frame's sprites, HUD elements, and `32×32` Plane A / Plane B metatiles into `data/texturepack/`.

### Deduplication & Matching

- **Deterministic `XXHash64`:** Every exported asset is hashed over its normalized, uncompressed 32-bit RGBA bytes (with canonical horizontal normalization for sprites **before** H/V flipping) so mirrored left/right copies are not exported twice.

- **Palette-Independent `RawCellHash`:** Each constituent `8×8` cell stores both:

  - `CellHash`: exact `XXHash64` of the 32 raw 4bpp VRAM bytes + active 16-entry CRAM palette row.

  - `RawCellHash`: `XXHash64` of the 32 raw 4bpp VRAM bytes + palette row index (ignoring CRAM color values). This allows ROM-extracted sprites to match seamlessly even during screen fades or palette variations across episodes.

### Overwrite Protection

Re-running the extractor, clicking **Export / Refresh Pack**, or pressing **`F3`** will **never overwrite** your work:

- Files placed in `data/texturepack/override/` always take priority and are never touched.

- In-place edited files are detected automatically by comparing their current **SHA-256** against `OriginalPngSha256` in `manifest.json`. Once modified, their status becomes `edited` and future dumps skip them.


## Folder & File Architecture (`data/texturepack/`)

```
data/texturepack/
├── pack.json                # Pack metadata (name, version, expected scale, ROM SHA-1, timestamp)
├── manifest.json            # Full hash → relative path, dimensions, palette, status, and 8×8 cell map
├── catalog.csv              # Spreadsheet-friendly asset index for artists
├── override/                # Your edited/remastered PNGs (highest priority, never overwritten)
├── sprites/
│   ├── sketch/              # Sketch Turner composite animation frames
│   ├── roadkill/            # Roadkill (the pet rat) composite frames
│   ├── enemies/             # Common enemies, mutants, and bosses
│   └── items_fx/            # Items, dynamite, pickups, explosions, sparks, and effects
├── panels_bg/               # 32×32 (4×4 tile) background metatiles grouped by scene/page (e.g. intro_menu/, ep1_p1/)
├── ui_hud/                  # Health bar, portraits, inventory, panel borders, speech bubbles, logos, and text
└── uncategorized/           # Graphics that cannot yet be automatically classified
```

### Reference Table

| Path | Purpose |
| - | - |
| `pack.json` | Metadata for the pack (`Name`, `Version`, `ExpectedScale`, `SupportedScales`, `GeneratedUtc`, `RomSha1`). |
| `manifest.json` | Maps each deterministic `XXHash64` entry to its `RelativePath`, `Category`, `OrigWidth`/`OrigHeight`, `Origin`, `Episode`, `Page`, `PaletteRow`, `Flags`, `Status` (`original` / `edited`), `OriginalPngSha256`, and `Cells` (`CellHash`, `RawCellHash`, `LocalX`, `LocalY`, `HFlip`, `VFlip`). |
| `catalog.csv` | Human-readable CSV table (`hash,status,category,relative_path,orig_w,orig_h,origin,episode,page,palette_row,flags`) to filter and track progress in Excel, LibreOffice, or scripts. |
| `sprites/sketch/` | Assembled frames of Sketch Turner. |
| `sprites/roadkill/` | Assembled frames of Roadkill. |
| `sprites/enemies/` | Assembled frames of enemies and bosses. |
| `sprites/items_fx/` | Items, weapons, projectiles, and visual effects. |
| `panels_bg/` | Grouped `32×32` comic panel background blocks, split into subfolders when the stage/scene is known (such as `intro_menu/` or `ep1_p1/`). |
| `ui_hud/` | HUD graphics, portraits, comic frames, speech balloons, onomatopoeia, and title/splash UI elements. |
| `uncategorized/` | Any exported graphic or unreferenced sprite sheet not confidently assigned to another category. |
| `override/` | Recommended folder for **all** custom/remastered PNGs. Takes priority over the base folders and is never overwritten by re-dumps. |



## Quick Tutorial: Where and How to Save Enhanced Textures

### Step 1 — Open the Texture Pack Folder

In the **COMIX SHARP** launcher, go to **Settings** and click **Open Folder** next to *Custom HD Texture Pack (1x / 2x / 4x)*. This opens `data/texturepack/` directly.

*(If you are missing assets from a later stage, play to that screen and press **`F3`** to dump them.)*

### Step 2 — Edit or Upscale a PNG

Pick any file from the extracted folders — for example:

- A sprite: `sprites/sketch/0123456789ABCDEF_f0000_56x64.png`

- A background block: `panels_bg/intro_menu/7ED179A70B188DA1_32x32.png`

Keep these rules in mind when saving your improved version:

- Save as **8-bit-per-channel PNG** (24-bit RGB or **32-bit RGBA** with true transparency, non-interlaced).

- Keep the **exact same aspect ratio** as the original (recommended scales: **`2x`** or **`4x`**, e.g. `32×32` → `128×128`, `56×64` → `224×256`).

- Keep transparent background pixels transparent (`alpha = 0`).

### Step 3 — Save Inside `override/` (Recommended)

Keeping your edited textures inside `data/texturepack/override/` keeps the originals intact and makes your pack easy to back up.

`TexturePackRuntime` recognizes **two** layouts inside `override/`:

1. **Mirrored relative path (best for organization):**

```
Original: data/texturepack/panels_bg/intro_menu/7ED179A70B188DA1_32x32.png
Override: data/texturepack/override/panels_bg/intro_menu/7ED179A70B188DA1_32x32.png

Original: data/texturepack/sprites/sketch/0123456789ABCDEF_f0000_56x64.png
Override: data/texturepack/override/sprites/sketch/0123456789ABCDEF_f0000_56x64.png
```

2. **Flat hash filename:**

```
Override: data/texturepack/override/7ED179A70B188DA1.png
Override: data/texturepack/override/0123456789ABCDEF.png
```

*(You can also edit the PNG in place inside `sprites/` or `panels_bg/` — its SHA-256 will differ from `OriginalPngSha256`, so it will be loaded and protected from overwrites too — though `override/` is cleaner.)*

### Step 4 — Test Immediately with Hot-Reload (`F2`)

1. Make sure **Custom HD Texture Pack (1x / 2x / 4x)** is checked in **Settings**.

2. Launch the game (or keep it running).

3. Press **`F2`** in-game to **hot-reload** all edited textures without restarting — a toast will confirm how many edited entries were loaded.

To revert any texture back to the original game graphic, simply delete its copy from `override/`.


## Legal Notice

**COMIX SHARP** is an independent fan-made software project. It does **not** ship, bundle, or distribute any Sega Mega Drive / Genesis ROM, sprite sheet, tile, background, logo, audio sample, or other copyrighted material from *Comix Zone*. All files generated under `data/texturepack/` originate exclusively from the ROM file provided locally by the user.

