# COMIX SHARP

**COMIX SHARP** is a cross-platform C\# / .NET 8 static recompilation project and enhanced PC port runner for **Comix Zone (USA)** (Sega Mega Drive / Genesis). On first launch with a user-supplied ROM, it validates and copies the ROM into the local `data/rom` directory, statically recompiles the Motorola 68000 machine code into native .NET assemblies via Roslyn, and launches the game through an OpenGL 3.3 + OpenAL runtime with high-framerate rendering, modern upscaling/anti-aliasing, remastered audio, save states with screenshots, and an Avalonia desktop launcher.


## Installing Dependencies (Command Line)

COMIX SHARP targets **.NET 8 (`net8.0`)**. All NuGet dependencies (`Avalonia`, `Silk.NET`, `Microsoft.CodeAnalysis.CSharp`, `OpenAL.Soft.Native`) are restored automatically by the .NET CLI.

### Windows (PowerShell)

Install the .NET 8 SDK using `winget` (Windows 10/11):

```
winget install Microsoft.DotNet.SDK.8
```

Verify installation:

```
dotnet --version
```

### Linux (Ubuntu / Debian)

```
sudo apt-get update
sudo apt-get install -y dotnet-sdk-8.0 libgl1 libopenal1 libx11-6 libxcursor1 libxrandr2 libxi6 libxinerama1
```

### Linux (Fedora / Arch)

```
# Fedora
sudo dnf install -y dotnet-sdk-8.0 mesa-libGL openal-soft libX11 libXcursor libXrandr libXi libXinerama

# Arch Linux
sudo pacman -S --needed dotnet-sdk-8.0 mesa openal libx11 libxcursor libxrandr libxi libxinerama
```

### macOS (Homebrew)

```
brew install --cask dotnet-sdk@8
```


## Building a Release Build (Command Line)

Clone the repository and run the following commands from the project root (`ComixRecomp.sln`):

```
# 1. Restore NuGet packages
dotnet restore ComixRecomp.sln

# 2. Build the full solution in Release configuration
dotnet build ComixRecomp.sln -c Release --no-restore
```

### Running the App

- **Windows:**

```
.\src\ComixRecomp.App\bin\Release\net8.0\ComixSharp.exe
```

- **Linux / macOS (or via `dotnet`):**


```
dotnet src/ComixRecomp.App/bin/Release/net8.0/ComixSharp.dll
```

### Creating a Standalone Publish Folder (Optional)

To bundle the application for redistribution (excluding any user ROM or save data):

```
# Windows x64
dotnet publish src/ComixRecomp.App/ComixRecomp.App.csproj -c Release -r win-x64 --self-contained false -o publish/win-x64

# Linux x64
dotnet publish src/ComixRecomp.App/ComixRecomp.App.csproj -c Release -r linux-x64 --self-contained false -o publish/linux-x64
```

COMIX SHARP also ships a [`recomplauncher.json`](file:///C:/Users/zecsh/Desktop/Comix%20Recomp/recomplauncher.json) manifest supporting `--prepare`, `--play`, `--rom`, `--data-dir`, and `--selftest` CLI flags.


## Technical Details

### 1. Solution Architecture (6 Modules)

- **`ComixRecomp.Core`** — Mega Drive / Genesis hardware machine (`GenesisMachine`), Motorola 68000 interpreter & memory bus, VDP scanline renderer, 6-button joypad state, ROM validator/importer (`RomStore`), save-state serialization (`CZRS` format + PNG encoder), and `CheatEngine`.

- **`ComixRecomp.Recompiler`** — Static 68000-to-C\# recompiler (`v3`) powered by Roslyn (`Microsoft.CodeAnalysis.CSharp 4.8.0`) that emits chunked native C\# assemblies (`ComixZone.Recompiled.dll`) into `data/recomp` with automatic interpreter fallback for dynamic/RAM code and bit-exact VDP verification (`0 / 71,680` pixel difference vs. pure interpreter).

- **`ComixRecomp.Sound`** — Dedicated Z80 sound CPU core, YM2612 (OPN2) FM + Ch6 DAC synthesizer, SN76489 PSG, and optional audio remastering DSP (stereo widening, room reverb, bass boost).

- **`ComixRecomp.Runtime`** — Native OpenGL 3.3 (`Silk.NET.OpenGL` + GLFW) and OpenAL (`Silk.NET.OpenAL`) game host, frame pacing (30 / 60 / 90 / 120 / Unlimited FPS with automatic VSync bypass above 60 FPS), keyboard/gamepad/XInput/Bluetooth input mapping, and particle system.

- **`ComixRecomp.App` (`ComixSharp`)** — Cross-platform Avalonia `11.2.3` desktop launcher with ROM onboarding, Recompiler console, Save States manager with PNG thumbnails, live shader preview renderer, 6-button controller mapper, and Cheats panel.

- **`ComixRecomp.Tools`** — Automated verification harness validating Z80/YM2612 self-tests, ROM SHA-1 import, static recompilation determinism, save-state round-trips, and cheat engine memory patches.

### 2. Graphics & VDP Pipeline

- **Clean Native VDP + Extended Sprite Budget:** Keeps the VDP active viewport at native `320×224` so unstreamed VRAM nametable columns outside `0..319` never corrupt surrounding comic panels, while lifting the hardware 20-sprite / 320-pixel per-scanline dropout limit so layered scenes (such as Alissa's radio portrait, speech bubbles, and HUD elements) render completely without missing scanline slices.

- **Original HUD Preservation:** `Vdp` tags top-right Mega Drive HUD sprites in `LayerMap` (`192`), allowing OpenGL fragment shaders to exclude the original life bar and 3 inventory boxes from temporal motion-warping, vector ink outlines, selective bloom, and anti-aliasing blur.

- **Multi-Pass OpenGL 3.3 Renderer (`GlRenderer`):**

  1. **Temporal High-FPS Pass (`interpolate.frag.glsl`)** — Motion-adaptive sub-frame interpolation for smooth motion above 60 FPS.

  2. **Upscale & Remaster Pass (`upscale_remaster.frag.glsl`)** — Nearest, Sharp Bilinear, xBR, ScaleFX, and MMPX filters with contrast-gated Adaptive Vector Ink Outlines, saturation control, and optional CRT scanlines.

  3. **Selective Dynamic Bloom (`bloom_extract.frag.glsl` + `bloom_blur.frag.glsl`)** — Quarter-resolution separable Gaussian glow targeting bright, saturated effects (explosions, sparks, lightning) while excluding low-saturation white comic gutters.

  4. **Anti-Aliasing & Composite Pass (`aa_present.frag.glsl`)** — FXAA / SMAA-style directional edge smoothing plus screen-blended bloom.

  5. **High-Res OpenGL Particles (`ParticleSystem`)** — Preallocated 256-particle pool spawning high-resolution sparks and inked smoke over detected gameplay flash bursts.

### 3. Audio, Input & Gameplay Features

- **GEMS Audio Driver & Remastering:** Full cycle-stepped Z80 + YM2612 + PSG synthesis routed through OpenAL Soft with configurable latency (`20–200 ms`), Original vs. Remastered profiles, master volume, stereo width, reverb, and bass boost.

- **Controller & Keyboard Support:** Full 6-button Mega Drive layout (`Up/Down/Left/Right`, `A/B/C/X/Y/Z`, `Start`, `Mode`), built-in SDL/GLFW controller mappings, XInput and Bluetooth controller hot-plug notifications, and analog deadzone configuration.

- **Save States, Cheats & Hotkeys:** 10 persistent save slots with PNG previews, RAM-verified cheats (Invincibility, Stage Select, Unlimited Continues, and Pro Action Replay codes), and in-game hotkeys (`F4` Cheats, `F5`/`F6`/`F7` Save/Cycle/Load slot, `F8` Aspect ratio, `F9` Remaster toggle, `F10` Audio profile, `F11` Fullscreen, `F12` Upscale filter, `Esc` Pause).


## Legal Notice & Disclaimer

COMIX SHARP is a **non-commercial, unofficial fan project** provided strictly for educational, archival, and software preservation purposes.

- **No copyrighted game data is included:** This repository does not contain the *Comix Zone* ROM, tiles, sprites, music, sound effects, or any Sega proprietary assets.

- **User-supplied ROM required:** You must legally own and supply your own *Comix Zone (USA)* ROM file to use the recompiler and play the game.

- **Trademarks:** *Comix Zone*, *Sega*, *Mega Drive*, and *Genesis* are registered trademarks of Sega Corporation. This project is not affiliated with, endorsed by, or sponsored by Sega Corporation.

