<div align="center">

**English** | [Русский](README.ru.md)

# OsuRender

**Standalone Windows osu!standard replay renderer and real-time previewer**

Built from scratch in C# / .NET 8 with OpenGL 3.3 (Silk.NET), Dear ImGui, NAudio, and FFmpeg (NVENC / libx264). Works 100% offline.

[![CI](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml/badge.svg)](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![OpenGL 3.3](https://img.shields.io/badge/OpenGL-3.3%20Core-5586A4?logo=opengl&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-22C55E.svg)](LICENSE)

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

- **Fast Hardware-Accelerated MP4 Export** — Renders `.osr` replays + `.osu` / `.osz` beatmaps directly to MP4 at 720p, 1080p, 1440p, 4K, or custom resolutions and 30 / 60 / 120 / 144 / 240 FPS. Supports NVIDIA **NVENC H.264 / HEVC** via triple-buffered OpenGL PBO readback with automatic **libx264** software fallback.
- **Real-Time Preview with WASAPI Audio** — Watch any replay with synchronized music and hitsounds before exporting, with instant pause and seeking.
- **Modern Dark Launcher UI** — osu!lazer-inspired Dear ImGui interface featuring a native Windows DWM dark titlebar, sidebar navigation, beatmap background preview card, one-click resolution/FPS preset chips, native file dialogs, and Drag & Drop support (`.osr`, `.osz`, `.osu`).
- **Auto-Detected osu! Library** — Automatically reads `osu!.db` along with `Songs`, `Replays`, and `Skins` folders, and matches replays to beatmaps by MD5 hash.
- **Full osu! Skin Support** — Parses `skin.ini`, `@2x` HD textures, animated elements, custom combo colors, and hitsound banks, backed by a clean built-in procedural fallback skin.
- **Mods, Hit Simulation & Live PP** — Full visual and gameplay support for `HR`, `HD`, `EZ`, `DT`, `NC`, and `HT` (plus `NF`, `SO`, `PF`, `SD`, `FL` mod badges). Accurate osu!stable-style hit simulation drives combo, score, accuracy, HP, hit error bar, and live + final PP ported from `ppy/osu`.
- **Sensible Defaults & Full Customization** — Ships with 90% background dim, 70% music volume, 50% hitsound volume, snaking sliders, configurable cursor size/trail, and toggleable HUD widgets (score, combo, accuracy, HP bar, hit error meter, key overlay, live PP, mods, player info, progress bar).
- **100% Offline** — No accounts, API keys, or cloud services required.

---

## Benchmarks & Accuracy

| Category | Metric | Result |
| :--- | :--- | :--- |
| **Export Speed (RTX 4060)** | 1080p @ 60 FPS (`h264_nvenc`) | **~1,651 render FPS** (~27× realtime) |
| **Export Speed (RTX 4060)** | 720p @ 120 FPS (`h264_nvenc`) | **~3,921 render FPS** (~32× realtime) |
| **Hit Simulation** | Completed osu!standard test replays | **20 / 23 exact**; **23 / 23 within ≤ 2 hits** |
| **Star Rating** | vs. `rosu-pp-py` 4.0.2 | **≤ 0.03%** max error |
| **Performance Points (PP)** | vs. `rosu-pp-py` 4.0.2 | **≤ 0.61%** max error |

---

## Quick Start

### Prerequisites

- **Windows 10 / 11 (x64)** with an **OpenGL 3.3+** compatible GPU
- **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** (for building from source)
- Optional: NVIDIA GPU for NVENC hardware encoding (automatically falls back to CPU `libx264` if unavailable)

### Build Standalone Release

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
| Click bottom progress bar | Jump directly to timestamp |
| `Esc` | Exit preview and return to launcher |
| Drag & Drop (in launcher) | Load `.osr`, `.osz`, or `.osu` files directly |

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
│   │   └── Skinning/            # skin.ini parser, asset resolver & procedural fallback skin
│   └── OsuRender.App/           # Desktop application & rendering engine
│       ├── Export/              # Triple-buffered PBO -> FFmpeg NVENC/x264 video exporter
│       ├── Graphics/            # SpriteBatch, MSAA FBO, GPU SliderRenderer, GlTextRenderer
│       ├── Hud/                 # Score, accuracy, combo, HP, hit error, key overlay & live PP
│       ├── Preview/             # Real-time WASAPI audio player (NAudio)
│       ├── Scene/               # PlayfieldScene (background, objects, cursor & HUD compositor)
│       └── Ui/                  # Dear ImGui launcher, dark theme & Win32 DWM styling
├── tests/
│   └── OsuRender.Tests/         # xUnit tests (parsers, simulation, PP, skins, audio, export)
├── scripts/
│   ├── download-ffmpeg.ps1      # Downloads gyan.dev FFmpeg essentials into tools/ffmpeg/
│   └── build.ps1                # Self-contained Release publish script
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
