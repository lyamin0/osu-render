using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Input.Glfw;
using Silk.NET.OpenGL;
using Silk.NET.OpenGL.Extensions.ImGui;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;
using OsuRender.App.Ui;
using OsuRender.Core.Settings;

namespace OsuRender.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        bool smokeTest = args.Contains("--smoke", StringComparer.OrdinalIgnoreCase);
        string? screenshotPath = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase))
                screenshotPath = args[i + 1];
        }

        try
        {
            GlfwWindowing.RegisterPlatform();
            GlfwInput.RegisterPlatform();

            var settings = AppSettings.Load();

            var options = WindowOptions.Default with
            {
                Size = new Silk.NET.Maths.Vector2D<int>(1280, 760),
                Title = "OsuRender",
                VSync = true,
                IsVisible = !smokeTest && screenshotPath == null,
                API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3))
            };

            using var window = Window.Create(options);
            GL? gl = null;
            ImGuiController? imgui = null;
            IInputContext? input = null;
            LauncherApp? app = null;
            UiFonts? uiFonts = null;
            int frameCounter = 0;

            window.Load += () =>
            {
                if (window.Native?.Win32 is { } win32)
                    UiTheme.EnableWindowsDarkTitleBar(win32.Hwnd);

                gl = window.CreateOpenGL();
                input = window.CreateInput();

                string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                string regularPath = Path.Combine(fontsDir, "segoeui.ttf");
                string semiboldPath = Path.Combine(fontsDir, "seguisb.ttf");
                string boldPath = Path.Combine(fontsDir, "segoeuib.ttf");

                if (File.Exists(regularPath))
                {
                    var fontCfg = new ImGuiFontConfig(regularPath, 17, io => io.Fonts.GetGlyphRangesCyrillic());
                    imgui = new ImGuiController(gl, window, input, fontCfg, onConfigureIO: () =>
                    {
                        var io = ImGui.GetIO();
                        var ranges = io.Fonts.GetGlyphRangesCyrillic();
                        var reg = io.Fonts.Fonts[0];
                        var heading = File.Exists(semiboldPath)
                            ? io.Fonts.AddFontFromFileTTF(semiboldPath, 20f, null, ranges)
                            : reg;
                        var title = File.Exists(boldPath)
                            ? io.Fonts.AddFontFromFileTTF(boldPath, 26f, null, ranges)
                            : heading;
                        uiFonts = new UiFonts(reg, heading, title);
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

                UiTheme.ApplyModernDarkTheme();
                app = new LauncherApp(window, gl, input, settings, uiFonts);
            };

            window.Render += dt =>
            {
                if (gl == null || imgui == null || app == null) return;
                app.PumpPendingActivation();
                app.RenderFrame(dt, d => imgui.Update(d), () => imgui.Render());
                frameCounter++;

                if (smokeTest && frameCounter >= 5)
                {
                    window.Close();
                }
                else if (screenshotPath != null && frameCounter >= 35 && app.IsLibraryReady)
                {
                    SaveBackbufferPng(gl, window.FramebufferSize.X, window.FramebufferSize.Y, screenshotPath);
                    window.Close();
                }
                else if (screenshotPath != null && frameCounter >= 180)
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
                settings.Save();
                app?.Dispose();
                imgui?.Dispose();
                input?.Dispose();
                gl?.Dispose();
            };

            window.Run();
        }
        catch (Exception ex)
        {
            try
            {
                string logPath = Path.Combine(AppContext.BaseDirectory, "crash.log");
                File.WriteAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{ex}");
            }
            catch { }

            if (smokeTest || screenshotPath != null)
            {
                Console.Error.WriteLine(ex);
                Environment.Exit(1);
            }
            else
            {
                MessageBox.Show(
                    $"Ошибка запуска OsuRender:\n\n{ex.Message}\n\nПодробности записаны в crash.log",
                    "OsuRender — Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Environment.Exit(1);
            }
        }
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
}
