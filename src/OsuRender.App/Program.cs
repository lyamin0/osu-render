using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Input.Glfw;
using Silk.NET.OpenGL;
using Silk.NET.OpenGL.Extensions.ImGui;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;
using OsuRender.App.Export;
using OsuRender.App.Graphics;
using OsuRender.App.Scene;
using OsuRender.App.Ui;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using OsuRender.Core.Skinning;

namespace OsuRender.App;

public static class Program
{
    private static readonly nint DpiAwarenessContextPerMonitorAwareV2 = -4;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(nint dpiContext);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    public static string CurrentVersion
    {
        get
        {
            var v = typeof(Program).Assembly.GetName().Version;
            if (v == null) return "1.5.0";
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // Enable Per-Monitor v2 DPI awareness before GLFW or WinForms initializes
        try
        {
            SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        }
        catch { }

        bool smokeTest = args.Contains("--smoke", StringComparer.OrdinalIgnoreCase);
        bool renderCli = args.Contains("--render", StringComparer.OrdinalIgnoreCase);
        string? screenshotPath = null;
        string? initialTab = null;
        double? previewFrameMs = null;
        string? previewSkin = null;
        string? osrPath = null;
        string? osuPath = null;
        string? outPath = null;
        int? cliWidth = null;
        int? cliHeight = null;
        int? cliFps = null;
        int? cliQuality = null;
        int? cliMotionBlur = null;
        VideoCodecType? cliCodec = null;
        bool? cliSnaking = null;
        bool? cliSnakingOut = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase))
                screenshotPath = args[i + 1];
            else if (args[i].Equals("--tab", StringComparison.OrdinalIgnoreCase))
                initialTab = args[i + 1];
            else if (args[i].Equals("--preview-frame", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pms))
                previewFrameMs = pms;
            else if (args[i].Equals("--skin", StringComparison.OrdinalIgnoreCase))
                previewSkin = args[i + 1];
            else if (args[i].Equals("--osr", StringComparison.OrdinalIgnoreCase))
                osrPath = args[i + 1];
            else if (args[i].Equals("--osu", StringComparison.OrdinalIgnoreCase))
                osuPath = args[i + 1];
            else if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase))
                outPath = args[i + 1];
            else if (args[i].Equals("--width", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int cw))
                cliWidth = cw;
            else if (args[i].Equals("--height", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int ch))
                cliHeight = ch;
            else if (args[i].Equals("--fps", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int cfps))
                cliFps = cfps;
            else if (args[i].Equals("--quality", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int cq))
                cliQuality = cq;
            else if (args[i].Equals("--motion-blur", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int cmb))
                cliMotionBlur = cmb;
            else if (args[i].Equals("--codec", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<VideoCodecType>(args[i + 1], ignoreCase: true, out var parsedCodec))
                cliCodec = parsedCodec;
            else if (args[i].Equals("--snaking", StringComparison.OrdinalIgnoreCase) && bool.TryParse(args[i + 1], out bool snk))
                cliSnaking = snk;
            else if (args[i].Equals("--snaking-out", StringComparison.OrdinalIgnoreCase) && bool.TryParse(args[i + 1], out bool snko))
                cliSnakingOut = snko;
        }

        bool isHeadless = smokeTest || renderCli || screenshotPath != null;

        try
        {
            var settings = AppSettings.Load();
            if (cliSnaking.HasValue) settings.SnakingSliders = cliSnaking.Value;
            if (cliSnakingOut.HasValue) settings.SnakingOutSliders = cliSnakingOut.Value;
            L10n.SetLanguage(settings.UiLanguage);

            if (renderCli)
            {
                int exitCode = RunHeadlessRender(settings, osrPath, osuPath, outPath, previewSkin, cliWidth, cliHeight, cliFps, cliCodec, cliQuality, cliMotionBlur);
                Environment.Exit(exitCode);
                return;
            }

            float dpiScale = GetSystemDpiScale();
            UiTheme.Scale = dpiScale;

            int initW = (int)MathF.Round(1280f * dpiScale);
            int initH = (int)MathF.Round(760f * dpiScale);
            ClampToPrimaryWorkArea(ref initW, ref initH);

            GlfwWindowing.RegisterPlatform();
            GlfwInput.RegisterPlatform();

            var options = WindowOptions.Default with
            {
                Size = new Silk.NET.Maths.Vector2D<int>(initW, initH),
                Title = "OsuRender",
                VSync = true,
                IsVisible = !isHeadless,
                API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3))
            };

            using var window = Window.Create(options);
            GL? gl = null;
            ImGuiController? imgui = null;
            IInputContext? input = null;
            LauncherApp? app = null;
            UiFonts? uiFonts = null;
            bool cleanedUp = false;
            int frameCounter = 0;
            int readyFrames = 0;
            var startSw = System.Diagnostics.Stopwatch.StartNew();

            window.Load += () =>
            {
                if (window.Native?.Win32 is { } win32)
                {
                    UiTheme.EnableWindowsDarkTitleBar(win32.Hwnd);
                    float winScale = GetWindowDpiScale(win32.Hwnd);
                    if (winScale > 0f && MathF.Abs(winScale - dpiScale) > 0.01f)
                    {
                        dpiScale = winScale;
                        int newW = (int)MathF.Round(1280f * dpiScale);
                        int newH = (int)MathF.Round(760f * dpiScale);
                        ClampToPrimaryWorkArea(ref newW, ref newH);
                        window.Size = new Silk.NET.Maths.Vector2D<int>(newW, newH);
                    }
                }

                UiTheme.Scale = dpiScale;

                gl = window.CreateOpenGL();
                input = window.CreateInput();

                string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                string regularPath = Path.Combine(fontsDir, "segoeui.ttf");
                string semiboldPath = Path.Combine(fontsDir, "seguisb.ttf");
                string boldPath = Path.Combine(fontsDir, "segoeuib.ttf");

                string bodyFontPath = File.Exists(semiboldPath) ? semiboldPath : regularPath;
                string headingFontPath = File.Exists(boldPath) ? boldPath : bodyFontPath;

                if (File.Exists(bodyFontPath))
                {
                    float regPx = MathF.Round(18f * dpiScale);
                    float headPx = MathF.Round(21f * dpiScale);
                    float titlePx = MathF.Round(27f * dpiScale);

                    imgui = new ImGuiController(gl, window, input, imGuiFontConfig: null, onConfigureIO: () =>
                    {
                        var io = ImGui.GetIO();
                        io.Fonts.Clear();
                        var ranges = io.Fonts.GetGlyphRangesCyrillic();
                        unsafe
                        {
                            ImFontConfig* rawCfg = ImGuiNative.ImFontConfig_ImFontConfig();
                            var cfg = new ImFontConfigPtr(rawCfg);
                            cfg.OversampleH = 3;
                            cfg.OversampleV = 1;
                            cfg.PixelSnapH = true;
                            cfg.RasterizerMultiply = 1.15f;
                            cfg.GlyphOffset = new System.Numerics.Vector2(0f, -MathF.Round(1f * dpiScale));

                            var reg = io.Fonts.AddFontFromFileTTF(bodyFontPath, regPx, cfg, ranges);
                            MergeCjkFonts(io, fontsDir, regPx, dpiScale);
                            var heading = io.Fonts.AddFontFromFileTTF(headingFontPath, headPx, cfg, ranges);
                            MergeCjkFonts(io, fontsDir, headPx, dpiScale);
                            var title = io.Fonts.AddFontFromFileTTF(headingFontPath, titlePx, cfg, ranges);

                            ImGuiNative.ImFontConfig_destroy(rawCfg);
                            uiFonts = new UiFonts(reg, heading, title);
                        }
                    });
                }
                else
                {
                    imgui = new ImGuiController(gl, window, input);
                }

                unsafe
                {
                    ImGui.GetIO().NativePtr->IniFilename = null;
                }

                UiTheme.ApplyModernDarkTheme(dpiScale);
                app = new LauncherApp(window, gl, input, settings, uiFonts, initialTab, isHeadless);
            };

            window.Render += dt =>
            {
                if (cleanedUp || gl == null || imgui == null || app == null) return;
                ImGui.SetCurrentContext(imgui.Context);
                app.PumpPendingActivation();
                if (cleanedUp || window.IsClosing) return;
                app.RenderFrame(dt, d => imgui.Update(d), () => imgui.Render());
                frameCounter++;

                if (app.IsLibraryReady) readyFrames++;

                if (smokeTest && frameCounter >= 5)
                {
                    window.Close();
                }
                else if (screenshotPath != null && previewFrameMs.HasValue && readyFrames >= 3)
                {
                    if (app.RenderPreviewFrameForScreenshot(previewFrameMs.Value, previewSkin))
                        SaveBackbufferPng(gl, window.FramebufferSize.X, window.FramebufferSize.Y, screenshotPath);
                    window.Close();
                }
                else if (screenshotPath != null && !previewFrameMs.HasValue && readyFrames >= 12)
                {
                    SaveBackbufferPng(gl, window.FramebufferSize.X, window.FramebufferSize.Y, screenshotPath);
                    window.Close();
                }
                else if (screenshotPath != null && startSw.Elapsed.TotalSeconds >= 8.0)
                {
                    SaveBackbufferPng(gl, window.FramebufferSize.X, window.FramebufferSize.Y, screenshotPath);
                    window.Close();
                }
            };

            window.FramebufferResize += size =>
            {
                gl?.Viewport(0, 0, (uint)size.X, (uint)size.Y);
            };

            window.Closing += () =>
            {
                if (cleanedUp) return;
                cleanedUp = true;
                if (!isHeadless)
                    settings.Save();
                app?.Dispose();
                imgui?.Dispose();
                input?.Dispose();
                gl?.Dispose();
            };

            window.Initialize();
            while (!window.IsClosing)
            {
                window.DoEvents();
                app?.ProcessPreviewWindow();

                if (window.IsClosing)
                    break;

                bool idleMinimized = window.WindowState == WindowState.Minimized
                    && !(app?.IsPreviewOpen ?? false)
                    && !(app?.IsExporting ?? false);

                if (idleMinimized)
                {
                    Thread.Sleep(16);
                    continue;
                }

                window.DoUpdate();
                if (!window.IsClosing)
                    window.DoRender();

                if (!window.IsClosing)
                {
                    app?.RenderPreviewWindow();
                    app?.ProcessPreviewWindow();
                    if (imgui != null)
                        ImGui.SetCurrentContext(imgui.Context);
                }
            }

            if (!cleanedUp)
            {
                cleanedUp = true;
                if (!isHeadless)
                    settings.Save();
                app?.Dispose();
                imgui?.Dispose();
                input?.Dispose();
                gl?.Dispose();
            }
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                string logPath = Path.Combine(AppSettings.AppDataDirectory, "crash.log");
                File.WriteAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{ex}");
            }
            catch { }

            if (isHeadless)
            {
                Console.Error.WriteLine(ex);
                Environment.Exit(1);
            }
            else
            {
                MessageBox.Show(
                    L10n.CrashMessage(ex.Message),
                    L10n.CrashTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Environment.Exit(1);
            }
        }
    }

    private static float GetSystemDpiScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 72)
                return Math.Clamp(dpi / 96f, 1.0f, 2.5f);
        }
        catch { }
        return 1.0f;
    }

    private static float GetWindowDpiScale(nint hwnd)
    {
        if (hwnd == 0) return 0f;
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi >= 72)
                return Math.Clamp(dpi / 96f, 1.0f, 2.5f);
        }
        catch { }
        return 0f;
    }

    private static void ClampToPrimaryWorkArea(ref int w, ref int h)
    {
        try
        {
            var wa = Screen.PrimaryScreen?.WorkingArea ?? Rectangle.Empty;
            if (wa.Width > 0 && wa.Height > 0)
            {
                w = Math.Min(w, Math.Max(800, wa.Width - 20));
                h = Math.Min(h, Math.Max(600, wa.Height - 48));
            }
        }
        catch { }
    }

    private static unsafe void SaveBackbufferPng(GL gl, int w, int h, string path)
    {
        byte[] rgba = new byte[w * h * 4];
        fixed (byte* p = rgba)
            gl.ReadPixels(0, 0, (uint)w, (uint)h, Silk.NET.OpenGL.PixelFormat.Rgba, PixelType.UnsignedByte, p);

        using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        byte* dst = (byte*)data.Scan0;
        for (int y = 0; y < h; y++)
        {
            int srcY = h - 1 - y;
            byte* dstRow = dst + y * data.Stride;
            for (int x = 0; x < w; x++)
            {
                int srcIdx = (srcY * w + x) * 4;
                dstRow[x * 4] = rgba[srcIdx + 2];     // B
                dstRow[x * 4 + 1] = rgba[srcIdx + 1]; // G
                dstRow[x * 4 + 2] = rgba[srcIdx];     // R
                dstRow[x * 4 + 3] = 255;              // A
            }
        }
        bmp.UnlockBits(data);
        bmp.Save(path, ImageFormat.Png);
    }

    private static unsafe void MergeCjkFonts(ImGuiIOPtr io, string fontsDir, float pxSize, float dpiScale)
    {
        (string[] Candidates, nint Ranges)[] groups =
        {
            (new[] { "meiryo.ttc", "YuGothM.ttc", "msgothic.ttc" }, io.Fonts.GetGlyphRangesJapanese()),
            (new[] { "malgun.ttf" }, io.Fonts.GetGlyphRangesKorean()),
            (new[] { "msyh.ttc", "simhei.ttf" }, io.Fonts.GetGlyphRangesChineseSimplifiedCommon())
        };

        ImFontConfig* rawMergeCfg = ImGuiNative.ImFontConfig_ImFontConfig();
        try
        {
            var mcfg = new ImFontConfigPtr(rawMergeCfg);
            mcfg.MergeMode = true;
            mcfg.OversampleH = 1;
            mcfg.OversampleV = 1;
            mcfg.PixelSnapH = true;
            mcfg.GlyphOffset = new System.Numerics.Vector2(0f, -MathF.Round(1f * dpiScale));

            foreach (var (candidates, cjkRanges) in groups)
            {
                foreach (var file in candidates)
                {
                    string full = Path.Combine(fontsDir, file);
                    if (File.Exists(full))
                    {
                        io.Fonts.AddFontFromFileTTF(full, pxSize, mcfg, cjkRanges);
                        break;
                    }
                }
            }
        }
        finally
        {
            ImGuiNative.ImFontConfig_destroy(rawMergeCfg);
        }
    }

    private static int RunHeadlessRender(
        AppSettings settings,
        string? osrPath,
        string? osuPath,
        string? outPath,
        string? skinArg,
        int? widthArg,
        int? heightArg,
        int? fpsArg,
        VideoCodecType? codecArg,
        int? qualityArg,
        int? motionBlurArg)
    {
        if (string.IsNullOrWhiteSpace(osrPath) || !File.Exists(osrPath) ||
            string.IsNullOrWhiteSpace(osuPath) || !File.Exists(osuPath) ||
            string.IsNullOrWhiteSpace(outPath))
        {
            Console.Error.WriteLine("Usage: OsuRender.exe --render --osr <replay.osr> --osu <beatmap.osu> --out <output.mp4> [--skin <name|dir>] [--width 1920] [--height 1080] [--fps 60] [--codec AutoNvenc|H264Nvenc|HevcNvenc|H264Amf|HevcAmf|H264Qsv|HevcQsv|LibX264] [--quality 20] [--motion-blur 1|2|4|8]");
            return 2;
        }

        if (widthArg.HasValue) settings.VideoWidth = widthArg.Value;
        if (heightArg.HasValue) settings.VideoHeight = heightArg.Value;
        if (fpsArg.HasValue) settings.Fps = fpsArg.Value;
        if (codecArg.HasValue) settings.Codec = codecArg.Value;
        if (qualityArg.HasValue) settings.Quality = qualityArg.Value;
        if (motionBlurArg.HasValue) settings.MotionBlurSamples = motionBlurArg.Value;
        settings.ValidateAndNormalize();

        string? skinDir = null;
        if (!string.IsNullOrWhiteSpace(skinArg))
        {
            if (Directory.Exists(skinArg))
                skinDir = skinArg;
            else if (!string.IsNullOrWhiteSpace(settings.OsuPath))
                skinDir = Path.Combine(settings.OsuPath, "Skins", skinArg);
        }
        else if (!string.IsNullOrWhiteSpace(settings.SelectedSkin) && !string.IsNullOrWhiteSpace(settings.OsuPath))
        {
            skinDir = Path.Combine(settings.OsuPath, "Skins", settings.SelectedSkin);
        }

        var map = BeatmapParser.ParseFile(osuPath);
        var replay = ReplayParser.ParseFile(osrPath);
        if (replay.GameMode != 0)
        {
            Console.Error.WriteLine(L10n.ErrOnlyStandard);
            return 2;
        }

        var diff = DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
        var sim = HitSimulator.Simulate(map, replay, diff);
        PpTimeline.PopulatePp(map, replay.Mods, sim);
        var skinData = SkinLoader.LoadSkin(skinDir, map.DirectoryPath, settings.UseBeatmapSkin);
        var audio = AudioMixer.Mix(map, sim, replay.Mods, diff.PreemptMs, skinDir,
            settings.MusicVolume, settings.HitsoundVolume, settings.UseBeatmapHitsounds,
            skinData.Config.LayeredHitSounds,
            replayEndBeatmapMs: replay.Frames.Count > 0 ? replay.Frames[^1].Time : (double?)null);

        GlfwWindowing.RegisterPlatform();
        var options = WindowOptions.Default with
        {
            Size = new Silk.NET.Maths.Vector2D<int>(Math.Min(640, settings.VideoWidth), Math.Min(360, settings.VideoHeight)),
            Title = "OsuRender CLI",
            VSync = false,
            IsVisible = false,
            API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3))
        };

        int exitCode = 0;
        bool executed = false;
        using var window = Window.Create(options);
        GL? gl = null;
        window.Load += () => gl = window.CreateOpenGL();
        window.Render += _ =>
        {
            if (executed || gl == null) return;
            executed = true;
            try
            {
                using var scene = new PlayfieldScene(gl, settings.VideoWidth, settings.VideoHeight);
                using var skinRes = new SkinResources(gl, skinData);
                scene.LoadSession(map, replay, diff, sim, skinRes, settings, audio.StartBeatmapMs, audio.EndBeatmapMs);
                using var exporter = new VideoExporter(
                    gl, scene, audio,
                    settings.VideoWidth, settings.VideoHeight, settings.Fps,
                    settings.Codec, settings.Quality, outPath,
                    motionBlurSamples: settings.MotionBlurSamples, nvencPreset: settings.NvencPreset,
                    edit: settings.FadeEdges ? new EditTimeline(audio.DurationRealMs / 1000,
                        [new Cut(0, audio.DurationRealMs / 1000)], true) : null);
                exporter.RunToCompletion();
                if (!string.IsNullOrEmpty(exporter.ErrorMessage))
                {
                    Console.Error.WriteLine($"Export failed: {exporter.ErrorMessage}");
                    exitCode = 1;
                }
                else
                {
                    Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"Rendered {exporter.TotalFrames} frames using {exporter.CodecUsed} at {exporter.RenderFps:0} fps in {exporter.ElapsedSeconds:0}s -> {exporter.OutputPath}"));
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                exitCode = 1;
            }
            finally
            {
                window.Close();
            }
        };
        window.Closing += () => gl?.Dispose();
        window.Run();
        return exitCode;
    }
}
