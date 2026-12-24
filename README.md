<div align="center">

[English](README.md) | [Русский](README.ru.md)

# OsuRender

**Offline osu!standard replay renderer and real-time preview for Windows**

Render an `.osr` replay and its `.osu` beatmap to MP4. Trim the replay, arrange the HUD and combine highlights in a single preview window.

[![CI](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml/badge.svg)](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/lyamin0/osu-render?color=FF5C9E&label=Download)](https://github.com/lyamin0/osu-render/releases/latest)
![Windows x64](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
[![MIT License](https://img.shields.io/badge/License-MIT-22C55E.svg)](LICENSE)

### [Download the latest installer](https://github.com/lyamin0/osu-render/releases/latest/download/OsuRender-Setup.exe)

Windows x64 · self-contained · FFmpeg included · no administrator rights required

</div>

**Open the editor** → select a replay → **Preview** → **HUD** or **Shorts**. [Editor guide and shortcuts](#preview-editor)

> The screenshots show the `main` branch. If the editor tabs are missing from your installed release, [build the app from source](#build-from-source).

---

## Screenshots

<p align="center">
  <img src="docs/assets/gameplay-eden.webp" alt="OsuRender gameplay preview" width="100%" />
</p>

<p align="center">
  <img src="docs/assets/hud-editor-en.png" alt="Moving and scaling the live PP counter on the HUD grid" width="100%" />
</p>

<p align="center">
  <img src="docs/assets/shorts-editor-en.png" alt="Shorts timeline with two 15-second highlights selected" width="100%" />
</p>

<details>
<summary>Launcher and sample renders</summary>

<p align="center">
  <img src="docs/assets/launcher.png" alt="OsuRender launcher" width="100%" />
</p>

<table>
  <tr>
    <td width="50%"><img src="docs/assets/render-1.png" alt="Rendered gameplay frame 1" width="100%" /></td>
    <td width="50%"><img src="docs/assets/render-2.png" alt="Rendered gameplay frame 2" width="100%" /></td>
  </tr>
</table>

<p align="center">
  <img src="docs/assets/render-shorts.png" alt="Vertical 9:16 Shorts render" width="320" />
</p>

</details>

---

## Highlights

- **Replay video export:** render osu!standard `.osr` replays with their `.osu` beatmaps to MP4 at resolutions up to 4K, common frame rates up to 240 FPS, and a dedicated vertical 9:16 TikTok/Shorts layout with safe zones, full-width playfield band, cover card, and centered key/hit-error overlay.
- **GPU encoding:** NVIDIA NVENC, AMD AMF, and Intel QSV, with automatic fallback to `libx264`. Optional 2x/4x/8x motion blur.
- **Best Moment auto-trim & smooth live PP:** find the highest-intensity 52-second highlight clip in one click and render a smoothly animated live PP counter, UR meter, strain graph, and end-of-play results screen.
- **Separate real-time preview:** the preview opens in its own window while the launcher stays open. Preview audio is synchronized; pause, seek with the arrow keys, or drag the timeline. Close the preview with Esc or its window close button.
- **Two cursor trail styles:** osu!-authentic, time-spaced fading stamps, or a longer, smoother continuous ribbon.
- **Skins and gameplay visuals:** osu! skin assets, HD textures, combo colors, slider animation, hitsounds, mods, and configurable HUD elements.
- **Batch queue and CLI:** queue several replays or run headless exports from a script.
- **English and Russian interface:** saved settings, skin selection, osu! library scanning, and drag-and-drop replay/beatmap support.
- **Offline by default:** no account or cloud service is needed. The optional GitHub update check can be disabled.

## Install

1. Download `OsuRender-Setup.exe` from [the latest GitHub release](https://github.com/lyamin0/osu-render/releases/latest).
2. Run the installer and launch OsuRender from the Start Menu or Desktop.
3. Select a replay and its beatmap, open **Preview** to check it, then export to MP4.

The installer includes the .NET 8 runtime and FFmpeg. Existing installations can use the in-app update notification.

## Preview editor

- **HUD** lets you drag visible widgets, snap to edges and change scale, tint, opacity, text font and shadow. Pick the output aspect ratio before opening Preview. Save and load JSON presets containing separate landscape and portrait layouts.
- **Shorts** suggests highlights for a 3–60 second clip length. Click to preview a suggestion, check it to include it or add a manual range. A nonempty selection replaces the trim range. Overlapping ranges merge and separate clips play in chronological order with short dips to black and silence.
- **Fade 3s** fades both picture and sound at the outer edges of the entire edit. On edits shorter than six seconds each fade takes half the running time. Use **Play edit** to preview the result.
- **Results** compares the simulation with the .osr header and marks differences in pink.

Click **Apply** to keep changes. Queue entries retain independent settings. The video tab supports NVENC presets P1–P7 (default P4) and optional NVENC AV1 with libx264 fallback.

### Visual trimming

Open **Preview** or click **Edit clip** in the video settings. The preview keeps your export aspect ratio, including 9:16. Bars below the video show note density and red dots mark misses. Drag the pink handles to trim the clip. You can also start with **Best moment** in the launcher.

Click **Apply**, then **Render to MP4** or **+ Queue**. To keep several clips from one replay, queue each selection separately. Choose **Reset** then **Apply** to restore the full replay.

| Input | Action |
| --- | --- |
| `Space` | Play / pause |
| `Left` / `Right` | Seek by 5 seconds |
| Click or drag on the timeline | Scrub anywhere, including outside the selection |
| `I` / `O` | Set the in / out point at the playhead |
| `,` / `.` | Step back / forward by one frame at the export FPS |
| `L` | Toggle looping the selection |
| `Enter` | Apply the trim and return to the launcher |
| `Esc` or close button | Discard edits and close preview |

## Command-line rendering

```powershell
OsuRender.exe --render `
  --osr "C:\path\to\replay.osr" `
  --osu "C:\path\to\beatmap.osu" `
  --out "C:\path\to\video.mp4" `
  --width 1920 --height 1080 --fps 60 --codec AutoNvenc
```

Optional arguments include `--skin`, `--quality`, and `--motion-blur`. Run `OsuRender.exe --render` without required paths to print the full usage line.

Use `--codec Av1Nvenc` for AV1 on supported NVIDIA GPUs. If the encoder is unavailable, the app falls back to H.264 via `libx264`.

## Build from source

Requirements: Windows 10/11 x64, .NET 8 SDK, and an OpenGL 3.3-compatible GPU. To build the app and installer, install Inno Setup 6 as well.

```powershell
git clone https://github.com/lyamin0/osu-render.git
cd osu-render
.\scripts\download-ffmpeg.ps1
dotnet build OsuRender.sln -c Release
dotnet test OsuRender.sln -c Release
.\scripts\build.ps1
```

Launch `publish\OsuRender\OsuRender.exe`. To create the installer, run `scripts\build-installer.ps1` after installing Inno Setup 6.

## Limitations

- osu!standard only; osu!taiko, osu!catch, and osu!mania are not supported.
- Storyboards and beatmap video backgrounds are not rendered.
- Cursor-dance and multi-replay knockout modes are not implemented.

## Credits and license

OsuRender is released under the [MIT License](LICENSE). Difficulty and performance calculations are based on [ppy/osu](https://github.com/ppy/osu) (MIT). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for dependency attributions.
