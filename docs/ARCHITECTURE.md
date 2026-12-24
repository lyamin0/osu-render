# OsuRender Architecture

OsuRender is split into two projects so that all beatmap parsing, replay decoding, hit simulation, difficulty/PP computation, skin loading, and offline audio mixing remain completely decoupled from OpenGL and desktop UI concerns:

- **`OsuRender.Core`** — Pure .NET 8 headless engine (testable without a GPU or window).
- **`OsuRender.App`** — Silk.NET + OpenGL 3.3 Core renderer, Dear ImGui launcher, NAudio WASAPI previewer, and FFmpeg video exporter.

---

## High-Level System Flowchart

```mermaid
flowchart TD
    subgraph Inputs["Inputs & Local Library"]
        OSU["Beatmap (.osu / .osz)"]
        OSR["Replay (.osr)"]
        DB["osu!.db & Skins/"]
    end

    subgraph Core["OsuRender.Core (Headless Engine)"]
        LIB["Library<br/>OsuDbReader, OsuLibrary"]
        BM["Beatmaps<br/>BeatmapParser, SliderPath,<br/>Stacking, DifficultyMods"]
        RP["Replays<br/>ReplayParser (LZMA), ReplayWriter"]
        SIM["Simulation<br/>HitSimulator, ScoreProcessor,<br/>PpTimeline"]
        DIFF["Difficulty / PP<br/>OsuDifficultyCalculator,<br/>OsuPerformanceCalculator"]
        SKIN["Skinning<br/>SkinLoader (skin.ini, @2x),<br/>ProceduralSkin"]
        AUD["Audio<br/>AudioMixer (48 kHz Stereo),<br/>FfmpegHelper"]
        SET["Settings<br/>AppSettings (settings.json)"]
    end

    subgraph App["OsuRender.App (OpenGL 3.3 + Desktop UI)"]
        UI["Ui<br/>LauncherApp, UiTheme<br/>(Dear ImGui + Win32 DWM)"]
        GFX["Graphics<br/>SpriteBatch, SliderRenderer,<br/>GlFramebuffer, GlTexture,<br/>GlTextRenderer, SkinResources"]
        HUD["Hud<br/>HudRenderer"]
        SCENE["Scene<br/>PlayfieldScene"]
        PREV["Preview<br/>PreviewPlayer (NAudio WASAPI)"]
        EXP["Export<br/>VideoExporter<br/>(MSAA FBO -> 3x PBO -> FFmpeg)"]
    end

    subgraph Outputs["Outputs"]
        WIN["Real-Time Window + Audio"]
        MP4["MP4 Video (NVENC / libx264 + AAC)"]
    end

    DB --> LIB
    OSU --> BM
    OSR --> RP
    LIB --> UI
    SET --> UI

    BM --> SIM
    RP --> SIM
    BM --> DIFF
    DIFF --> SIM
    SIM --> AUD
    SKIN --> AUD

    SIM --> SCENE
    BM --> SCENE
    RP --> SCENE
    SKIN --> GFX
    GFX --> SCENE
    HUD --> SCENE

    UI --> PREV
    UI --> EXP
    AUD --> PREV
    AUD --> EXP
    SCENE --> PREV
    SCENE --> EXP

    PREV --> WIN
    EXP --> MP4
```

---

## Module Breakdown

### `OsuRender.Core`

| Namespace | Key Types | Responsibility |
| :--- | :--- | :--- |
| `Beatmaps` | `BeatmapParser`, `BeatmapModels`, `SliderPath`, `Stacking`, `Mods`, `DifficultyMods` | Parses `.osu` files (and extracts `.osz` archives), builds linear/perfect-circle/Bezier/Catmull slider paths, applies HR/EZ/DT/HT/NC mod transforms and osu!stable object stacking, and computes AR preempt/fade-in, CS radius, OD hit windows, and clock rate. |
| `Replays` | `ReplayParser`, `ReplayWriter`, `ReplayModels` | Decodes `.osr` headers and LZMA-compressed cursor/key frames (with round-trip writer support for unit tests). |
| `Simulation` | `HitSimulator`, `ScoreProcessor`, `PpTimeline`, `SimulationModels` | Evaluates replay cursor and key presses against beatmap objects using stable-style hit windows, slider tick/repeat tracking, spinner spins, HP drain, score, combo, hit-error offsets, and incremental live PP samples. |
| `Difficulty` | `OsuDifficultyCalculator`, `OsuPerformanceCalculator`, `OsuRatingCalculator`, `Skills`, `Evaluators` | Port of `ppy/osu` (MIT) osu!standard aim, speed, and flashlight skill evaluators for accurate star rating and performance points (both live and final). |
| `Skinning` | `SkinLoader`, `SkinModels`, `ProceduralSkin` | Parses `skin.ini`, resolves `@2x` high-DPI sprites and animated frames with beatmap-skin override support, and synthesizes crisp procedural textures whenever skin assets are missing. |
| `Audio` | `AudioMixer`, `MixedAudio`, `FfmpegHelper` | Decodes the beatmap music track (resampling/pitch-shifting for DT/NC/HT via FFmpeg) and mixes timed normal/soft/drum hitsounds into a single 48 kHz 32-bit float stereo buffer used identically by both preview and export. |
| `Library` | `OsuDbReader`, `OsuLibrary` | Parses `osu!.db` binary records and scans `Songs/`, `Replays/`, and `Skins/` directories asynchronously so the UI stays responsive. |
| `Settings` | `AppSettings` | Persists user preferences (`OsuPath`, resolution, FPS, codec, CQ quality, dim, volumes, HUD toggles) to `settings.json` with versioned defaults. |

---

### `OsuRender.App`

| Namespace | Key Types | Responsibility |
| :--- | :--- | :--- |
| `Ui` | `LauncherApp`, `UiTheme` | Manages application state (`Launcher`, `Preparing`, `Preview`, `Exporting`), renders the dark ImGui workspace with Win32 DWM dark titlebar, handles Drag & Drop (`.osr`/`.osz`/`.osu`) and native file dialogs, and coordinates background session preparation. |
| `Graphics` | `SpriteBatch`, `SliderRenderer`, `GlFramebuffer`, `GlShader`, `GlTexture`, `GlTextRenderer`, `SkinResources` | OpenGL 3.3 Core 2D rendering layer. `SliderRenderer` renders slider bodies using a depth-tested cone/extrusion shader pass into an offscreen FBO followed by a border/gradient composite pass (with mesh caching and snaking slider support). `SpriteBatch` batches textured quads and primitives with premultiplied/standard blending. |
| `Scene` | `PlayfieldScene` | Orchestrates per-frame rendering at an arbitrary `beatmapTimeMs`: dimmed background (with break brightening), 512×384 osu! playfield projection, stacked hit circles, snaking sliders, spinners, approach circles, follow points, judgements, cursor & cursor trail, and delegates HUD rendering. |
| `Hud` | `HudRenderer` | Performs binary search over `SimulationResult.Timeline` to draw skin-font score, accuracy, combo, mod badges, HP bar, hit-error bar, K1/K2/M1/M2 key overlay, live PP box, player/map header, and playback progress bar. |
| `Preview` | `PreviewPlayer` | Streams `MixedAudio` to Windows WASAPI via NAudio (`WasapiOut`), exposing thread-safe play/pause and millisecond seeking so `PlayfieldScene` locks frames directly to the audio clock. |
| `Export` | `VideoExporter` | Drives deterministic offline rendering from start to end of the replay using an MSAA OpenGL FBO, asynchronous pixel-buffer readback, and an FFmpeg child process. |

---

## Editing and session reuse

The launcher snapshots settings and cuts when adding a queue item. It can reuse the most recent prepared map, simulation, skin and mixed audio when the source paths, asset timestamps and mix settings still match. The editor works on a separate settings snapshot until Apply.

`ClipTimeline` holds the in/out points in real seconds. `ShortsFinder` ranks candidates from object spacing and simulation events. The selected ranges are sorted and merged before `EditTimeline` maps each output frame or PCM sample to a source time and gain. Preview and export share that mapping. The video gain is applied after motion blur, before conversion to NV12.

`StudioPanel` uses the drawn sprite bounds for mouse selection. `HudLayout` stores separate portrait and landscape styles with normalized offsets. Transient screen bounds are excluded from presets and queue snapshots.

## Export Pipeline (MSAA FBO -> Triple-Buffered PBO -> FFmpeg)

To maximize GPU throughput without stalling the OpenGL pipeline on `glReadPixels`, `VideoExporter` uses a 3-slot Pixel Buffer Object (`GL_PIXEL_PACK_BUFFER`) ring:

```mermaid
flowchart LR
    A["Step Beatmap Clock<br/>t += (1000 / FPS) * clockRate"] --> B["PlayfieldScene.Draw()<br/>4x MSAA GlFramebuffer"]
    B --> C["glBlitFramebuffer<br/>Resolve to Single-Sample FBO"]
    C --> V["Convert and flip to BT.709 NV12 on GPU"]
    V --> D["glGetTexImage -> PBO[i % 3]"]
    D --> E["glGetBufferSubData from PBO[(i - 2) % 3]<br/>Copy into reusable pipe buffer"]
    E --> F["Pipe NV12 to FFmpeg stdin<br/>Video encoder + Temp WAV -> AAC"]
    F --> G["Output .mp4"]
```

1. **Audio Pre-Mix.** The app writes the selected range from `MixedAudio` to a temporary 16-bit PCM WAV before rendering. Full replay exports write the entire mix.
2. **Codec Selection:** `AutoNvenc` probes `h264_nvenc` via a fast null FFmpeg invocation and falls back to `libx264` if NVENC is unavailable. The explicit `Av1Nvenc` option probes `av1_nvenc`.
3. **Chunked Frame Stepping:** `LauncherApp` calls `VideoExporter.StepBatch(...)` for ~25 ms slices per UI tick so the ImGui progress modal (FPS, ETA, progress bar, cancel button) remains responsive.
4. **Final Flush:** When the final frame is queued, the remaining in-flight PBOs are drained, `ffmpeg` stdin is closed cleanly, and the temporary WAV file is deleted on disposal.

## Renderer benchmark

Run `dotnet run -c Release --project tools/RenderBench -- "<osu! folder>" "<beatmap MD5 prefix>" before.json 5` with a local replay and FFmpeg available. To compare a later build, use `after.json 5 before.json` for the final arguments. Use the same input, GPU and encoder. The harness uses silent PCM and measures scene drawing separately from MP4 export. It also checks sampled frame hashes against the reference report.
