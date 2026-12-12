<div align="center">

**English** | [Русский](README.ru.md)

# OsuRender

**Standalone Windows osu!standard replay renderer and real-time previewer**

Built from scratch in C# / .NET 8 with OpenGL 3.3 (Silk.NET), Dear ImGui, NAudio, and FFmpeg (NVENC / AMF / QSV / libx264). Renders 100% offline, with optional one-click updates.

[![CI](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml/badge.svg)](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyamin0/osu-render?color=FF5C9E&label=Download)](https://github.com/lyamin0/osu-render/releases/latest)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![OpenGL 3.3](https://img.shields.io/badge/OpenGL-3.3%20Core-5586A4?logo=opengl&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-22C55E.svg)](LICENSE)

<br/>

### [Download OsuRender-Setup.exe (Windows x64)](https://github.com/lyamin0/osu-render/releases/latest/download/OsuRender-Setup.exe)
<sub>Single-file installer · No admin rights required · Includes .NET 8 & FFmpeg · Creates Desktop & Start Menu shortcut</sub>

</div>

---

## Screenshots

<p align="center">
  <img src="docs/assets/launcher.png" alt="OsuRender Launcher UI" width="100%" />
</p>

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/render-1.png" alt="Rendered Gameplay Frame 1" width="100%" />
    </td>
    <td width="50%">
      <img src="docs/assets/render-2.png" alt="Rendered Gameplay Frame 2" width="100%" />
    </td>
  </tr>
</table>

---

## Features

- **Fast Hardware-Accelerated MP4 Export & Motion Blur** — Renders `.osr` replays + `.osu` / `.osz` beatmaps directly to MP4 at 720p, 1080p, 1440p, 4K, 9:16 Shorts (`1080×1920`), or custom resolutions and 30 / 60 / 120 / 144 / 240 FPS. Supports **NVIDIA NVENC**, **AMD AMF**, and **Intel QSV** (H.264 / HEVC) via triple-buffered OpenGL PBO readback with automatic **libx264** software fallback, plus optional float16 sub-frame **Motion Blur** (`2x / 4x / 8x`).
- **Quick Presets, Batch Queue & Headless CLI** — One-click export presets (`1080p 60`, `1080p 120`, `1440p 60`, `Shorts 9:16`), sequential **Batch Queue** rendering, and a headless `--render` CLI mode for scripting exports without opening the UI.
- **Real-Time Preview with WASAPI Audio** — Watch any replay with synchronized music and hitsounds before exporting, with instant pause, keyboard seeking, and smooth drag-scrubbing along the progress bar.
- **Modern High-DPI Dark Launcher UI (`EN` / `RU`, CJK Ready)** — Per-Monitor v2 DPI-aware osu!lazer-inspired Dear ImGui interface with Japanese/Korean/Chinese system font merging, English default localization with a live `EN | RU` toggle, replay sorting (`Date / Accuracy / Stars / Title`), virtualized scrolling, native dialogs, and Drag & Drop support (`.osr`, `.osz`, `.osu`).
- **Smart Auto-Detected osu! Library** — Automatically locates osu!stable via Windows Registry and drive scanning (excluding osu!lazer), reads `osu!.db` along with custom `BeatmapDirectory` paths from `osu!.*.cfg`, scans `Songs`, `Replays`, optional `Data\r` autosaved replays, and `Skins`, and matches replays to beatmaps by MD5 hash.
- **Full osu! Skin & Authentic Visual Fidelity** — Parses `skin.ini`, `@2x` HD textures, animated elements, custom combo colors, and hitsound banks (plus procedural fallback skin), with authentic AA-skirt sliders, snaking-in & snaking-out sliders, configurable slider body opacity, osu! authentic or continuous cursor trails, hit lighting, spinner/slider audio loops, and clean results screen.
- **Mods, Hit Simulation & danser-Style HUD** — Full visual and gameplay support for `HR`, `HD`, `EZ`, `DT`, `NC`, `HT`, and `FL` Flashlight vignette (plus `NF`, `SO`, `PF`, `SD`, `V2` mod badges). Top-left danser-style Live PP + `100 / 50 / Miss` counters, Strain Graph, Hit Error Meter, Key Overlay, and Results Screen with UR / cv.UR.
- **In-App Update Notifications & 1-Click Auto-Updater** — Automatically checks GitHub Releases on startup (toggleable in Visuals settings) and lets you download and install new releases in one click without losing your saved settings.
- **Persistent Settings & Custom Defaults** — All selections (language, default skin, osu! folder, resolution, FPS, codec, audio volumes, dim, and HUD toggles) are automatically saved in `%LOCALAPPDATA%\OsuRender\`. You can pin your favorite skin as default or save/restore your entire custom defaults profile in one click. Factory defaults: 90% background dim, 70% music volume, 50% hitsound volume.
- **Offline Rendering** — No accounts, API keys, or cloud services required (startup update check is optional and can be turned off).

---

## Benchmarks & Accuracy

| Category | Metric | Result |
| :--- | :--- | :--- |
| **Export Speed (RTX 4060)** | 1080p @ 60 FPS (`h264_nvenc`) | **~1,850 render FPS** (~30× realtime) |
| **Export Speed (RTX 4060)** | 720p @ 120 FPS (`h264_nvenc`) | **~4,990 render FPS** (~41× realtime) |
| **Hit Simulation** | Completed osu!standard test replays | **20 / 23 exact**; **23 / 23 within ≤ 2 hits** |
| **Star Rating** | vs. `rosu-pp-py` 4.0.2 (`lazer=False`) | **≤ 0.02%** max error |
| **Performance Points (PP)** | vs. `rosu-pp-py` 4.0.2 (`lazer=False`) | **≤ 0.05%** max error |

---

## Quick Start

### Option 1 — Easy Windows Installer (Recommended)

1. Download **[OsuRender-Setup.exe](https://github.com/lyamin0/osu-render/releases/latest/download/OsuRender-Setup.exe)** from [GitHub Releases](https://github.com/lyamin0/osu-render/releases/latest).
2. Run the installer (no administrator rights, .NET SDK, or FFmpeg setup required).
3. Launch **OsuRender** from your Desktop or Start Menu.

### Option 2 — Build from Source

#### Prerequisites

- **Windows 10 / 11 (x64)** with an **OpenGL 3.3+** compatible GPU
- **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** (for building from source)
- Optional: NVIDIA GPU for NVENC hardware encoding (automatically falls back to CPU `libx264` if unavailable)
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) to package `OsuRender-Setup.exe` via `.\scripts\build-installer.ps1`

#### Build Standalone Release

```powershell
git clone https://github.com/lyamin0/osu-render.git
cd osu-render

# 1. Download FFmpeg (ffmpeg.exe & ffprobe.exe) into tools\ffmpeg\
.\scripts\download-ffmpeg.ps1

# 2. Build self-contained Windows x64 release into publish\OsuRender\
.\scripts\build.ps1

# 3. Launch OsuRender
.\publish\OsuRender\OsuRender.exe
```

### Run & Test During Development

```powershell
dotnet build OsuRender.sln -c Release
dotnet test OsuRender.sln -c Release --no-build
dotnet run --project src\OsuRender.App -c Release
```

> **Note:** Integration tests look for a local osu! installation via the `OSU_PATH` environment variable and gracefully skip when it is not present.

---

## Preview Controls

| Input | Action |
| :--- | :--- |
| `Space` | Play / Pause |
| `Left` / `Right` | Seek backward / forward by 5 seconds |
| Click or drag bottom progress bar | Jump / scrub smoothly to timestamp |
| `Esc` | Exit preview and return to launcher |
| `OsuRender.exe --render --osr ... --osu ... --out ...` | Headless CLI render (`--width`, `--height`, `--fps`, `--codec`, `--motion-blur`) |

---

## Project Structure

```text
osu-render/
├── src/
│   ├── OsuRender.Core/          # Headless core library (no OpenGL/UI dependencies)
│   │   ├── Audio/               # 48 kHz stereo music + hitsound mixer & FFmpeg locator
│   │   ├── Beatmaps/            # .osu parser, slider curves, stacking, mods & difficulty scaling
│   │   ├── Difficulty/          # Star rating & PP calculator ported from ppy/osu
│   │   ├── Library/             # osu!.db binary reader & Songs/Replays/Skins scanner
│   │   ├── Replays/             # .osr LZMA parser & writer
│   │   ├── Settings/            # JSON-persisted app & render presets
│   │   ├── Simulation/          # Stable-style hit judge, score processor & live PP timeline
│   │   ├── Skinning/            # skin.ini parser, asset resolver & procedural fallback skin
│   │   └── Updates/             # GitHub Releases version check, download & silent auto-updater
│   └── OsuRender.App/           # Desktop application & rendering engine
│       ├── Export/              # Triple-buffered PBO -> FFmpeg NVENC/x264 video exporter
│       ├── Graphics/            # SpriteBatch, MSAA FBO, GPU SliderRenderer, GlTextRenderer
│       ├── Hud/                 # Score, accuracy, combo, HP, hit error, key overlay & live PP
│       ├── Preview/             # Real-time WASAPI audio player (NAudio)
│       ├── Scene/               # PlayfieldScene (background, objects, cursor & HUD compositor)
│       └── Ui/                  # High-DPI Dear ImGui launcher, EN/RU L10n, dark theme & DWM
├── installer/
│   └── OsuRender.iss            # Inno Setup 6 Windows installer script (EN/RU)
├── tests/
│   └── OsuRender.Tests/         # xUnit tests (parsers, simulation, PP, skins, audio, updater)
├── scripts/
│   ├── download-ffmpeg.ps1      # Downloads gyan.dev FFmpeg essentials into tools/ffmpeg/
│   ├── build.ps1                # Self-contained Release publish script
│   └── build-installer.ps1      # Builds publish/OsuRender-Setup.exe via Inno Setup 6
├── docs/
│   ├── ARCHITECTURE.md          # System architecture & rendering pipeline overview
│   └── assets/                  # README screenshots
└── .github/workflows/ci.yml     # Windows GitHub Actions build & test workflow
```

For a deeper technical walkthrough of the rendering, audio, simulation, and export pipelines, see [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Current Limitations

- **osu!standard only** — osu!taiko, osu!catch, and osu!mania are not supported.
- **No storyboards or video backgrounds** — Static beatmap backgrounds with configurable dim and break brightening are rendered instead.
- **Single-replay rendering** — Cursor dance and multi-replay knockout modes are not implemented.

---

## Credits & License

- Licensed under the **[MIT License](LICENSE)**.
- Difficulty and performance calculation logic in `src/OsuRender.Core/Difficulty/` is ported from **[ppy/osu](https://github.com/ppy/osu)** (MIT License).
- Built with **Silk.NET**, **ImGui.NET**, **NAudio**, **StbImageSharp**, **LZMA-SDK**, and **FFmpeg**.
- Full third-party attributions and license texts are available in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
