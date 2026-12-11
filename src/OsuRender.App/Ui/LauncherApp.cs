using System.Diagnostics;
using System.Numerics;
using System.Windows.Forms;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;
using OsuRender.App.Export;
using OsuRender.App.Graphics;
using OsuRender.App.Preview;
using OsuRender.App.Scene;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using OsuRender.Core.Skinning;

namespace OsuRender.App.Ui;

public sealed class LauncherApp : IDisposable
{
    private enum AppMode
    {
        Launcher,
        Preparing,
        Preview,
        Exporting
    }

    private enum NavSection
    {
        Replays,
        Skin,
        Video,
        Visuals
    }

    private sealed class PreparedSession
    {
        public required Beatmap Map { get; init; }
        public required Replay Replay { get; init; }
        public required BeatmapDifficulty Difficulty { get; init; }
        public required SimulationResult Simulation { get; init; }
        public required SkinData SkinData { get; init; }
        public required MixedAudio Audio { get; init; }
    }

    private readonly IWindow _window;
    private readonly GL _gl;
    private readonly AppSettings _settings;
    private readonly PlayfieldScene _scene;
    private readonly UiFonts? _fonts;

    private AppMode _mode = AppMode.Launcher;
    private NavSection _activeSection = NavSection.Replays;
    private bool _pendingActionIsExport;
    private string _prepareStatus = string.Empty;
    private string _statusMessage = string.Empty;
    private string _errorMessage = string.Empty;

    private OsuLibrary _library = new();
    private bool _libraryLoading;
    private bool _libraryLoaded;
    private string _osuPathInput = string.Empty;
    private string _replayFilter = string.Empty;

    private readonly Dictionary<string, string> _droppedBeatmapsByMd5 = new(StringComparer.OrdinalIgnoreCase);
    private Replay? _selectedReplay;
    private string? _selectedReplayBeatmapPath;
    private string _selectedReplayTitle = string.Empty;
    private int _selectedReplayIndex = -1;

    // Preview thumbnail of the currently selected beatmap's background
    private GlTexture? _cardBgTexture;
    private string _cardBgLoadedMapPath = string.Empty;
    private string? _pendingCardBgImagePath;

    private string _outputFileName = "render.mp4";
    private int _resPresetIndex = 1; // 1080p
    private string? _userDefaultSkin;
    private bool _hasUserDefaults;

    private PreparedSession? _activeSession;
    private SkinResources? _activeSkinRes;
    private PreviewPlayer? _previewPlayer;
    private VideoExporter? _exporter;
    private string _lastExportedFile = string.Empty;
    private PreparedSession? _pendingPrepared;

    public bool IsLibraryReady => _libraryLoaded && !_libraryLoading;

    private static readonly (string Label, int W, int H)[] ResPresets =
    {
        ("720p", 1280, 720),
        ("1080p", 1920, 1080),
        ("1440p", 2560, 1440),
        ("4K", 3840, 2160),
        ("Своё", 0, 0)
    };

    private static readonly int[] FpsPresets = { 30, 60, 120, 144, 240 };

    public LauncherApp(IWindow window, GL gl, IInputContext input, AppSettings settings, UiFonts? fonts = null)
    {
        _window = window;
        _gl = gl;
        _settings = settings;
        _fonts = fonts;
        _scene = new PlayfieldScene(gl, window.FramebufferSize.X, window.FramebufferSize.Y);

        SyncPresetIndicesFromSettings();
        RefreshUserDefaultsCache();

        foreach (var kb in input.Keyboards)
            kb.KeyDown += OnKeyDown;
        foreach (var mouse in input.Mice)
            mouse.MouseDown += OnMouseDown;

        _window.FileDrop += OnFileDrop;

        string detected = OsuLibrary.DetectOsuPath(_settings.OsuPath);
        _settings.OsuPath = detected;
        _osuPathInput = detected;
        if (!string.IsNullOrEmpty(detected))
            ReloadLibraryAsync(detected);
        else
            _libraryLoaded = true;
    }

    private void SyncPresetIndicesFromSettings()
    {
        _resPresetIndex = 4;
        for (int i = 0; i < 4; i++)
        {
            if (ResPresets[i].W == _settings.VideoWidth && ResPresets[i].H == _settings.VideoHeight)
            {
                _resPresetIndex = i;
                break;
            }
        }
    }

    private void ReloadLibraryAsync(string osuPath)
    {
        if (_libraryLoading) return;
        _libraryLoading = true;
        _statusMessage = "Сканирую библиотеку osu!...";
        Task.Run(() =>
        {
            var lib = new OsuLibrary();
            lib.Load(osuPath);
            return lib;
        }).ContinueWith(t =>
        {
            _libraryLoading = false;
            _libraryLoaded = true;
            if (t.IsCompletedSuccessfully)
            {
                _library = t.Result;
                _statusMessage = $"Библиотека готова: {_library.Replays.Count} реплеев · {_library.Skins.Count} скинов · {_library.BeatmapIndex.Count:N0} карт";
                if (string.IsNullOrEmpty(_settings.SelectedSkin) && _library.Skins.Count > 0)
                {
                    string? defSkin = AppSettings.GetUserDefaultSkin();
                    _settings.SelectedSkin = (!string.IsNullOrEmpty(defSkin) && _library.Skins.Contains(defSkin, StringComparer.OrdinalIgnoreCase))
                        ? defSkin
                        : _library.Skins[0];
                    _settings.Save();
                }
                if (_selectedReplay == null && _library.Replays.Count > 0)
                    SelectReplayFromLibrary(0);
            }
            else
            {
                _errorMessage = t.Exception?.GetBaseException().Message ?? "Ошибка загрузки osu!";
            }
        });
    }

    private void OnFileDrop(string[] paths)
    {
        foreach (var path in paths)
            HandleOpenedFile(path);
    }

    private void HandleOpenedFile(string path)
    {
        if (!File.Exists(path)) return;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        _errorMessage = string.Empty;

        try
        {
            if (ext == ".osr")
            {
                var replay = ReplayParser.ParseFile(path);
                if (replay.GameMode != 0)
                {
                    _errorMessage = "Поддерживается только режим osu!standard.";
                    return;
                }
                _selectedReplay = replay;
                _selectedReplayIndex = -1;
                ResolveSelectedReplayBeatmap();
                _statusMessage = $"Загружен реплей: {Path.GetFileName(path)}";
            }
            else if (ext == ".osz")
            {
                string cacheRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OsuRender", "osz_cache");
                var maps = BeatmapParser.ExtractAndParseOsz(path, cacheRoot);
                foreach (var m in maps)
                    _droppedBeatmapsByMd5[m.Md5Hash] = m.FilePath;
                _statusMessage = $"Распакован .osz: {maps.Count} сложностей.";
                if (_selectedReplay != null)
                    ResolveSelectedReplayBeatmap();
            }
            else if (ext == ".osu")
            {
                var m = BeatmapParser.ParseFile(path);
                _droppedBeatmapsByMd5[m.Md5Hash] = m.FilePath;
                _statusMessage = $"Загружена карта: {m.DisplayTitle}";
                if (_selectedReplay != null)
                    ResolveSelectedReplayBeatmap();
            }
        }
        catch (Exception ex)
        {
            _errorMessage = $"Ошибка чтения файла: {ex.Message}";
        }
    }

    private void SelectReplayFromLibrary(int index)
    {
        if (index < 0 || index >= _library.Replays.Count) return;
        _selectedReplayIndex = index;
        var entry = _library.Replays[index];
        _selectedReplay = ReplayParser.ParseFile(entry.FilePath);
        _selectedReplayTitle = entry.BeatmapTitle;
        _selectedReplayBeatmapPath = entry.BeatmapPath;
        if (_selectedReplayBeatmapPath == null)
            ResolveSelectedReplayBeatmap();
        QueueCardBackgroundLoad(_selectedReplayBeatmapPath);
        UpdateDefaultOutputName();
    }

    private void ResolveSelectedReplayBeatmap()
    {
        if (_selectedReplay == null) return;
        string md5 = _selectedReplay.BeatmapMd5;

        if (_droppedBeatmapsByMd5.TryGetValue(md5, out var dropped))
        {
            _selectedReplayBeatmapPath = dropped;
            var m = BeatmapParser.ParseFile(dropped);
            _selectedReplayTitle = m.DisplayTitle;
        }
        else
        {
            string? libPath = _library.FindBeatmapFileByMd5(md5);
            _selectedReplayBeatmapPath = libPath;
            if (libPath != null && _library.BeatmapIndex.TryGetValue(md5, out var entry))
                _selectedReplayTitle = $"{entry.Artist} - {entry.Title} [{entry.Difficulty}]";
            else
                _selectedReplayTitle = $"Карта не найдена (MD5: {md5})";
        }
        QueueCardBackgroundLoad(_selectedReplayBeatmapPath);
        UpdateDefaultOutputName();
    }

    private void QueueCardBackgroundLoad(string? mapPath)
    {
        if (string.IsNullOrEmpty(mapPath) || !File.Exists(mapPath))
        {
            lock (this) _pendingCardBgImagePath = string.Empty;
            return;
        }
        if (mapPath == _cardBgLoadedMapPath) return;
        _cardBgLoadedMapPath = mapPath;

        Task.Run(() =>
        {
            try
            {
                var m = BeatmapParser.ParseFile(mapPath);
                string? bg = string.IsNullOrEmpty(m.BackgroundFilename)
                    ? null
                    : AudioMixer.FindFileCaseInsensitive(m.DirectoryPath, m.BackgroundFilename);
                lock (this) _pendingCardBgImagePath = bg ?? string.Empty;
            }
            catch
            {
                lock (this) _pendingCardBgImagePath = string.Empty;
            }
        });
    }

    private void UpdateDefaultOutputName()
    {
        if (_selectedReplay == null) return;
        string raw = $"{_selectedReplay.PlayerName} - {_selectedReplayTitle} ({_selectedReplay.Mods.ToShortString()}).mp4";
        foreach (char ch in Path.GetInvalidFileNameChars())
            raw = raw.Replace(ch, '_');
        _outputFileName = raw;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int arg3)
    {
        if (_mode != AppMode.Preview || _previewPlayer == null || _activeSession == null)
            return;

        if (key == Key.Escape)
            ExitPreview();
        else if (key == Key.Space)
            _previewPlayer.TogglePause();
        else if (key == Key.Left)
            _previewPlayer.SeekBeatmapMs(_previewPlayer.CurrentBeatmapMs - 5000.0 * _activeSession.Difficulty.ClockRate);
        else if (key == Key.Right)
            _previewPlayer.SeekBeatmapMs(_previewPlayer.CurrentBeatmapMs + 5000.0 * _activeSession.Difficulty.ClockRate);
    }

    private void OnMouseDown(IMouse mouse, MouseButton button)
    {
        if (_mode != AppMode.Preview || _previewPlayer == null || _activeSession == null)
            return;
        if (button != MouseButton.Left) return;

        int w = Math.Max(1, _window.Size.X);
        int h = Math.Max(1, _window.Size.Y);
        if (mouse.Position.Y >= h - 24f)
        {
            double frac = Math.Clamp(mouse.Position.X / w, 0.0, 1.0);
            double targetMs = _activeSession.Audio.StartBeatmapMs +
                              frac * (_activeSession.Audio.EndBeatmapMs - _activeSession.Audio.StartBeatmapMs);
            _previewPlayer.SeekBeatmapMs(targetMs);
        }
    }

    public void RenderFrame(double dt, Action<float> updateImGui, Action renderImGui)
    {
        int w = Math.Max(1, _window.FramebufferSize.X);
        int h = Math.Max(1, _window.FramebufferSize.Y);

        if (_mode == AppMode.Preview && _previewPlayer != null)
        {
            double timeMs = _previewPlayer.CurrentBeatmapMs;
            _scene.Draw(timeMs, 0, w, h);

            updateImGui((float)dt);
            DrawPreviewControlsOverlay();
            renderImGui();
            return;
        }

        if (_mode == AppMode.Exporting && _exporter != null)
        {
            if (!_exporter.IsCompleted && !_exporter.IsCancelled)
                _exporter.StepBatch(25.0);
        }

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.Viewport(0, 0, (uint)w, (uint)h);
        _gl.ClearColor(UiTheme.BgWindow.X, UiTheme.BgWindow.Y, UiTheme.BgWindow.Z, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit);

        updateImGui((float)dt);
        DrawLauncherUi(w, h);
        renderImGui();
    }

    private void DrawPreviewControlsOverlay()
    {
        ImGui.SetNextWindowPos(new Vector2(16, 16), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, UiTheme.Hex(0x11141E, 0.78f));
        ImGui.PushStyleColor(ImGuiCol.Border, UiTheme.BorderSubtle);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);

        ImGui.Begin("##PreviewBar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings);
        if (ImGui.Button("<- Меню (Esc)"))
            ExitPreview();
        ImGui.SameLine();
        if (_previewPlayer != null && UiTheme.SecondaryButton(_previewPlayer.IsPlaying ? "Пауза (Space)" : "Играть (Space)", new Vector2(0, 0)))
            _previewPlayer.TogglePause();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, "  <- / -> : ±5с   |   Клик по полосе внизу: перемотка");
        ImGui.End();

        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);
    }

    private void DrawLauncherUi(int w, int h)
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(io.DisplaySize);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.Begin("##Root", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar();

        const float sidebarW = 228f;
        const float footerH = 74f;
        float mainH = MathF.Max(100f, io.DisplaySize.Y - footerH);

        // --- LEFT SIDEBAR ---
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.BgSidebar);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 20));
        ImGui.BeginChild("##Sidebar", new Vector2(sidebarW, io.DisplaySize.Y), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
        DrawSidebar(sidebarW, io.DisplaySize.Y);
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();

        // Subtle vertical divider between sidebar and main content
        var dl = ImGui.GetWindowDrawList();
        dl.AddLine(new Vector2(sidebarW, 0), new Vector2(sidebarW, io.DisplaySize.Y), UiTheme.Col32(UiTheme.BorderSubtle), 1f);

        // --- RIGHT AREA (Content + Footer) ---
        ImGui.SetCursorPos(new Vector2(sidebarW + 1f, 0));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.BgWindow);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(22, 18));
        ImGui.BeginChild("##MainContent", new Vector2(io.DisplaySize.X - sidebarW - 1f, mainH), ImGuiChildFlags.AlwaysUseWindowPadding);

        switch (_activeSection)
        {
            case NavSection.Replays: DrawReplaySection(); break;
            case NavSection.Skin: DrawSkinSection(); break;
            case NavSection.Video: DrawVideoSection(); break;
            case NavSection.Visuals: DrawVisualsSection(); break;
        }

        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();

        // --- BOTTOM FOOTER ---
        ImGui.SetCursorPos(new Vector2(sidebarW + 1f, mainH));
        dl.AddLine(new Vector2(sidebarW, mainH), new Vector2(io.DisplaySize.X, mainH), UiTheme.Col32(UiTheme.BorderSubtle), 1f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x131620));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(22, 14));
        ImGui.BeginChild("##Footer", new Vector2(io.DisplaySize.X - sidebarW - 1f, footerH), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
        DrawFooter();
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();

        ImGui.End();

        if (_mode == AppMode.Exporting && _exporter != null)
            DrawExportModal();
    }

    private void DrawSidebar(float sidebarW, float totalH)
    {
        // Brand Header with osu!-inspired circle emblem
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var center = new Vector2(p.X + 16, p.Y + 16);
        dl.AddCircleFilled(center, 14f, UiTheme.Col32(UiTheme.AccentPink));
        dl.AddCircle(center, 14f, UiTheme.Col32(Vector4.One), 32, 2.2f);
        dl.AddCircleFilled(center, 5f, UiTheme.Col32(Vector4.One));

        ImGui.SetCursorPos(new Vector2(54, 18));
        if (_fonts != null) ImGui.PushFont(_fonts.Title);
        ImGui.TextColored(UiTheme.TextPrimary, "OsuRender");
        if (_fonts != null) ImGui.PopFont();

        ImGui.SetCursorPos(new Vector2(54, 44));
        ImGui.TextColored(UiTheme.TextMuted, "osu!standard · OpenGL");

        ImGui.SetCursorPosY(82);
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UiTheme.TextMuted, "НАВИГАЦИЯ");
        ImGui.Spacing();

        if (UiTheme.NavItem("Реплеи и карты", _activeSection == NavSection.Replays))
            _activeSection = NavSection.Replays;
        if (UiTheme.NavItem("Скин", _activeSection == NavSection.Skin))
            _activeSection = NavSection.Skin;
        if (UiTheme.NavItem("Видео и кодек", _activeSection == NavSection.Video))
            _activeSection = NavSection.Video;
        if (UiTheme.NavItem("Вид, звук и HUD", _activeSection == NavSection.Visuals))
            _activeSection = NavSection.Visuals;

        // Bottom summary card inside sidebar
        float summaryH = 182f;
        float bottomY = MathF.Max(ImGui.GetCursorPosY() + 16f, totalH - summaryH - 18f);
        ImGui.SetCursorPosY(bottomY);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.BgCard);
        UiTheme.BeginCard("##SidebarSummary", new Vector2(-1, summaryH), padding: 12f);
        UiTheme.Text(UiTheme.TextMuted, "ТЕКУЩИЙ ПРЕСЕТ");
        ImGui.Spacing();
        UiTheme.Text(UiTheme.TextPrimary, $"{_settings.VideoWidth}×{_settings.VideoHeight} · {_settings.Fps} FPS");
        string codecShort = _settings.Codec switch
        {
            VideoCodecType.H264Nvenc => "NVENC H.264",
            VideoCodecType.HevcNvenc => "NVENC HEVC",
            VideoCodecType.LibX264 => "CPU x264",
            _ => "Авто (NVENC)"
        };
        UiTheme.Text(UiTheme.AccentCyan, $"{codecShort} · CQ {_settings.Quality}");
        UiTheme.Text(UiTheme.TextSecondary, $"Фон {_settings.BackgroundDim * 100:0}% · {_settings.MusicVolume * 100:0}% / {_settings.HitsoundVolume * 100:0}%");
        ImGui.Spacing();
        if (ImGui.Button("Сохранить по умолч.", new Vector2(-1, 28f)))
        {
            SaveAllAsDefaults();
        }
        UiTheme.EndCard();
        ImGui.PopStyleColor();
    }

    private void DrawFooter()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        const float btnW = 172f;
        const float btnH = 42f;
        float rightBtnsW = btnW * 2 + 12f;

        // Left status / error text
        ImGui.BeginChild("##FooterStatus", new Vector2(MathF.Max(100f, availW - rightBtnsW - 16f), 46f), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar);
        ImGui.SetCursorPosY(11f);
        if (_mode == AppMode.Preparing)
            ImGui.TextColored(UiTheme.AccentCyan, _prepareStatus);
        else if (!string.IsNullOrEmpty(_errorMessage))
            ImGui.TextColored(UiTheme.AccentRed, _errorMessage);
        else
            ImGui.TextColored(UiTheme.TextSecondary, _statusMessage);
        ImGui.EndChild();

        ImGui.SameLine();
        bool canRun = _selectedReplay != null && !string.IsNullOrEmpty(_selectedReplayBeatmapPath) && File.Exists(_selectedReplayBeatmapPath) && _mode == AppMode.Launcher;
        ImGui.BeginDisabled(!canRun);
        if (UiTheme.SecondaryButton("Предпросмотр", new Vector2(btnW, btnH)))
            StartSessionAsync(export: false);
        ImGui.SameLine();
        if (UiTheme.PrimaryButton("Рендер в MP4", new Vector2(btnW, btnH)))
            StartSessionAsync(export: true);
        ImGui.EndDisabled();
    }

    private void DrawReplaySection()
    {
        // Top card: osu! path + file pickers + drag&drop hint
        UiTheme.BeginCard("##SourceCard", new Vector2(-1, 114f), padding: 14f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, "Папка osu!:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Max(220f, ImGui.GetContentRegionAvail().X - 210f));
        ImGui.InputText("##OsuPath", ref _osuPathInput, 512);
        ImGui.SameLine();
        if (ImGui.Button("Обзор...", new Vector2(92, 0)))
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _osuPathInput };
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                _osuPathInput = dlg.SelectedPath;
                _settings.OsuPath = _osuPathInput;
                _settings.Save();
                ReloadLibraryAsync(_osuPathInput);
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Обновить", new Vector2(96, 0)))
        {
            _settings.OsuPath = _osuPathInput;
            _settings.Save();
            ReloadLibraryAsync(_osuPathInput);
        }

        ImGui.Spacing();
        if (ImGui.Button("Открыть .osr..."))
        {
            using var dlg = new OpenFileDialog { Filter = "osu! Replay (*.osr)|*.osr" };
            if (dlg.ShowDialog() == DialogResult.OK)
                HandleOpenedFile(dlg.FileName);
        }
        ImGui.SameLine();
        if (ImGui.Button("Открыть .osz / .osu..."))
        {
            using var dlg = new OpenFileDialog { Filter = "osu! Beatmap (*.osz;*.osu)|*.osz;*.osu" };
            if (dlg.ShowDialog() == DialogResult.OK)
                HandleOpenedFile(dlg.FileName);
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextMuted, "   Перетащите .osr / .osz / .osu прямо в окно программы");
        UiTheme.EndCard();

        ImGui.Spacing();

        // Two-column area: Left replay list, Right detail card with beatmap cover
        float remainH = ImGui.GetContentRegionAvail().Y;
        float leftW = ImGui.GetContentRegionAvail().X * 0.58f;

        // Left: Search + Replay List card
        UiTheme.BeginCard("##ReplayListCard", new Vector2(leftW, remainH), padding: 14f);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##Filter", "Поиск по названию карты, игроку или модам...", ref _replayFilter, 128);
        ImGui.Spacing();

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.BeginChild("##ReplayScroll", new Vector2(-1, -1), ImGuiChildFlags.None);
        if (_libraryLoading)
        {
            ImGui.TextColored(UiTheme.TextSecondary, "Загрузка списка реплеев...");
        }
        else if (_library.Replays.Count == 0)
        {
            ImGui.TextColored(UiTheme.TextMuted, "В папке Replays пока нет .osr файлов.");
        }
        else
        {
            var dl = ImGui.GetWindowDrawList();
            for (int i = 0; i < _library.Replays.Count; i++)
            {
                var r = _library.Replays[i];
                if (!string.IsNullOrWhiteSpace(_replayFilter))
                {
                    bool match = r.BeatmapTitle.Contains(_replayFilter, StringComparison.OrdinalIgnoreCase) ||
                                 r.PlayerName.Contains(_replayFilter, StringComparison.OrdinalIgnoreCase) ||
                                 r.Mods.ToShortString().Contains(_replayFilter, StringComparison.OrdinalIgnoreCase);
                    if (!match) continue;
                }

                bool selected = i == _selectedReplayIndex;
                var rowPos = ImGui.GetCursorScreenPos();
                float rowW = ImGui.GetContentRegionAvail().X;
                const float rowH = 50f;

                ImGui.PushID(i);
                bool clicked = ImGui.InvisibleButton("##Row", new Vector2(rowW, rowH));
                bool hovered = ImGui.IsItemHovered();
                ImGui.PopID();

                if (clicked) SelectReplayFromLibrary(i);

                var rowBg = selected ? UiTheme.AccentPink with { W = 0.16f }
                    : hovered ? UiTheme.BgCardHover
                    : UiTheme.Hex(0x161A25, 0.75f);
                dl.AddRectFilled(rowPos, rowPos + new Vector2(rowW, rowH), UiTheme.Col32(rowBg), 7f);

                if (selected)
                {
                    dl.AddRectFilled(rowPos + new Vector2(0, 7), rowPos + new Vector2(3.5f, rowH - 7),
                        UiTheme.Col32(UiTheme.AccentPink), 2f);
                }

                // Title (clipped cleanly)
                string modsStr = r.Mods.ToShortString();
                string accStr = $"{r.Accuracy:0.00}%";
                var accSz = ImGui.CalcTextSize(accStr);
                var modSz = ImGui.CalcTextSize(modsStr);
                float badgeW = modSz.X + 14f;

                // Right-aligned acc + mod pill
                float rightX = rowPos.X + rowW - 10f;
                dl.AddText(new Vector2(rightX - accSz.X, rowPos.Y + 8f), UiTheme.Col32(UiTheme.TextPrimary), accStr);

                Vector4 modCol = modsStr == "NM" ? UiTheme.TextMuted : UiTheme.AccentCyan;
                var modRectMin = new Vector2(rightX - badgeW, rowPos.Y + 26f);
                var modRectMax = new Vector2(rightX, rowPos.Y + 43f);
                dl.AddRectFilled(modRectMin, modRectMax, UiTheme.Col32(modCol with { W = 0.18f }), 4f);
                dl.AddText(new Vector2(modRectMin.X + 7f, modRectMin.Y + 1f), UiTheme.Col32(modCol), modsStr);

                // Left-aligned clipped map title + player subtitle
                float maxTextX = rightX - MathF.Max(accSz.X, badgeW) - 14f;
                dl.PushClipRect(rowPos + new Vector2(12, 0), new Vector2(maxTextX, rowPos.Y + rowH), true);
                dl.AddText(rowPos + new Vector2(12, 7), UiTheme.Col32(UiTheme.TextPrimary), r.BeatmapTitle);
                dl.AddText(rowPos + new Vector2(12, 27), UiTheme.Col32(UiTheme.TextSecondary), $"{r.PlayerName}  ·  {r.MaxCombo}x  ·  {r.Timestamp.ToLocalTime():dd.MM.yyyy}");
                dl.PopClipRect();

                ImGui.Dummy(new Vector2(0, 2));
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        UiTheme.EndCard();

        ImGui.SameLine();

        // Right: Selected Replay Detail Card with Beatmap Background Banner
        UiTheme.BeginCard("##ReplayDetailCard", new Vector2(0, remainH), padding: 0f);
        DrawSelectedReplayCard();
        UiTheme.EndCard();
    }

    private void DrawSelectedReplayCard()
    {
        if (_selectedReplay == null)
        {
            ImGui.SetCursorPos(new Vector2(18, 18));
            ImGui.TextColored(UiTheme.TextMuted, "Выберите реплей слева или перетащите .osr файл в окно.");
            return;
        }

        var dl = ImGui.GetWindowDrawList();
        var cardMin = ImGui.GetCursorScreenPos();
        float cardW = ImGui.GetContentRegionAvail().X;
        const float bannerH = 148f;

        // 1. Beatmap Background Banner
        var bannerMax = cardMin + new Vector2(cardW, bannerH);
        if (_cardBgTexture != null)
        {
            // Cover crop UV calculation
            float texAspect = (float)_cardBgTexture.Width / Math.Max(1, _cardBgTexture.Height);
            float boxAspect = cardW / bannerH;
            Vector2 uv0 = Vector2.Zero, uv1 = Vector2.One;
            if (texAspect > boxAspect)
            {
                float crop = (1f - boxAspect / texAspect) * 0.5f;
                uv0 = new Vector2(crop, 0);
                uv1 = new Vector2(1f - crop, 1);
            }
            else
            {
                float crop = (1f - texAspect / boxAspect) * 0.5f;
                uv0 = new Vector2(0, crop);
                uv1 = new Vector2(1, 1f - crop);
            }
            dl.AddImageRounded((nint)_cardBgTexture.Handle, cardMin, bannerMax, uv0, uv1, UiTheme.Col32(Vector4.One), 10f, ImDrawFlags.RoundCornersTop);
        }
        else
        {
            dl.AddRectFilledMultiColor(cardMin, bannerMax,
                UiTheme.Col32(UiTheme.Hex(0x23293E)), UiTheme.Col32(UiTheme.Hex(0x2D1E34)),
                UiTheme.Col32(UiTheme.Hex(0x1B1F2C)), UiTheme.Col32(UiTheme.Hex(0x1B1F2C)));
        }

        // Smooth dark gradient over bottom of banner for crisp text legibility
        dl.AddRectFilledMultiColor(
            cardMin + new Vector2(0, 20), bannerMax,
            UiTheme.Col32(new Vector4(0.06f, 0.07f, 0.10f, 0.25f)),
            UiTheme.Col32(new Vector4(0.06f, 0.07f, 0.10f, 0.25f)),
            UiTheme.Col32(UiTheme.BgCard with { W = 0.98f }),
            UiTheme.Col32(UiTheme.BgCard with { W = 0.98f }));

        // Player & Mods pills in top-left of banner
        ImGui.SetCursorPos(new Vector2(14, 12));
        UiTheme.DrawBadge(_selectedReplay.PlayerName, UiTheme.Hex(0x0F1117, 0.80f), UiTheme.TextPrimary);
        ImGui.SameLine();
        string mods = _selectedReplay.Mods.ToShortString();
        UiTheme.DrawBadge(mods, mods == "NM" ? UiTheme.Hex(0x0F1117, 0.72f) : UiTheme.AccentPink with { W = 0.85f }, Vector4.One);

        // Map title anchored near bottom of banner
        ImGui.SetCursorPos(new Vector2(16, bannerH - 44f));
        ImGui.PushTextWrapPos(cardW - 16f);
        if (_fonts != null) ImGui.PushFont(_fonts.Heading);
        ImGui.TextColored(UiTheme.TextPrimary, _selectedReplayTitle);
        if (_fonts != null) ImGui.PopFont();
        ImGui.PopTextWrapPos();

        // 2. Card Body Stats
        ImGui.SetCursorPos(new Vector2(16, bannerH + 12f));
        ImGui.BeginGroup();

        // Accuracy & Combo highlight row
        float statW = (cardW - 44f) * 0.5f;
        DrawStatTile("##AccTile", "ТОЧНОСТЬ", $"{_selectedReplay.Accuracy:0.00}%", UiTheme.AccentCyan, statW);
        ImGui.SameLine();
        DrawStatTile("##ComboTile", "МАКС. КОМБО", $"{_selectedReplay.MaxCombo}x", UiTheme.AccentPink, statW);

        ImGui.Spacing();

        // 300 / 100 / 50 / Miss grid
        float qW = (cardW - 56f) * 0.25f;
        DrawMiniCountTile("##C300", "300", _selectedReplay.Count300, UiTheme.AccentCyan, qW);
        ImGui.SameLine();
        DrawMiniCountTile("##C100", "100", _selectedReplay.Count100, UiTheme.AccentGreen, qW);
        ImGui.SameLine();
        DrawMiniCountTile("##C50", "50", _selectedReplay.Count50, UiTheme.AccentOrange, qW);
        ImGui.SameLine();
        DrawMiniCountTile("##CMiss", "MISS", _selectedReplay.CountMiss, UiTheme.AccentRed, qW);

        ImGui.Spacing();
        ImGui.TextColored(UiTheme.TextSecondary, $"Счёт: {_selectedReplay.TotalScore:N0}");
        ImGui.TextColored(UiTheme.TextSecondary, $"Дата: {_selectedReplay.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}");
        ImGui.Spacing();

        bool hasMap = !string.IsNullOrEmpty(_selectedReplayBeatmapPath) && File.Exists(_selectedReplayBeatmapPath);
        if (hasMap)
            UiTheme.DrawBadge("Карта найдена · готово к рендеру", UiTheme.AccentGreen with { W = 0.16f }, UiTheme.AccentGreen);
        else
            UiTheme.DrawBadge("Карта не найдена · перетащите .osz/.osu", UiTheme.AccentRed with { W = 0.18f }, UiTheme.AccentRed);

        ImGui.EndGroup();
    }

    private void DrawStatTile(string id, string label, string value, Vector4 accent, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x151822));
        UiTheme.BeginCard(id, new Vector2(width, 68f), padding: 11f);
        UiTheme.Text(UiTheme.TextMuted, label);
        if (_fonts != null) ImGui.PushFont(_fonts.Heading);
        UiTheme.Text(accent, value);
        if (_fonts != null) ImGui.PopFont();
        UiTheme.EndCard();
        ImGui.PopStyleColor();
    }

    private void DrawMiniCountTile(string id, string label, int count, Vector4 color, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x151822));
        UiTheme.BeginCard(id, new Vector2(width, 58f), padding: 9f);
        UiTheme.Text(color, label);
        UiTheme.Text(UiTheme.TextPrimary, count.ToString());
        UiTheme.EndCard();
        ImGui.PopStyleColor();
    }

    private void RefreshUserDefaultsCache()
    {
        _hasUserDefaults = AppSettings.HasUserDefaults();
        _userDefaultSkin = AppSettings.GetUserDefaultSkin();
    }

    private void SaveAllAsDefaults()
    {
        _settings.Save();
        _settings.SaveAsUserDefaults();
        RefreshUserDefaultsCache();
        _statusMessage = "Все текущие настройки (скин, видео, звук, HUD) сохранены как профиль по умолчанию!";
    }

    private void DrawSkinSection()
    {
        UiTheme.SectionTitle("Скин osu!", _fonts);

        UiTheme.BeginCard("##SkinPickerCard", new Vector2(-1, 192f), padding: 18f);
        UiTheme.Text(UiTheme.TextSecondary, "Установленный скин из папки Skins:");
        ImGui.Spacing();
        ImGui.SetNextItemWidth(460f);
        string previewSkin = string.IsNullOrEmpty(_settings.SelectedSkin) ? "(не выбран)" : _settings.SelectedSkin;
        if (ImGui.BeginCombo("##SkinCombo", previewSkin))
        {
            foreach (var skinName in _library.Skins)
            {
                bool sel = skinName.Equals(_settings.SelectedSkin, StringComparison.OrdinalIgnoreCase);
                if (ImGui.Selectable(skinName, sel))
                {
                    _settings.SelectedSkin = skinName;
                    _settings.Save();
                }
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        bool isDefaultSkin = !string.IsNullOrEmpty(_settings.SelectedSkin) &&
                             _settings.SelectedSkin.Equals(_userDefaultSkin, StringComparison.OrdinalIgnoreCase);
        if (isDefaultSkin)
        {
            UiTheme.DrawBadge("Скин по умолчанию", UiTheme.AccentGreen with { W = 0.16f }, UiTheme.AccentGreen);
        }
        else if (!string.IsNullOrEmpty(_settings.SelectedSkin))
        {
            if (UiTheme.SecondaryButton("Сделать скином по умолчанию", new Vector2(236f, 30f)))
            {
                _settings.SetDefaultSkin(_settings.SelectedSkin);
                RefreshUserDefaultsCache();
                _statusMessage = $"Скин по умолчанию сохранён: {_settings.SelectedSkin}";
            }
        }

        ImGui.Spacing();
        UiTheme.Text(UiTheme.TextMuted, $"Найдено скинов: {_library.Skins.Count}. Выбранный скин автоматически запоминается между запусками.");
        if (!string.IsNullOrEmpty(_userDefaultSkin))
            UiTheme.Text(UiTheme.TextSecondary, $"Сохранённый скин по умолчанию: {_userDefaultSkin}");
        UiTheme.EndCard();

        ImGui.Spacing();

        UiTheme.BeginCard("##SkinOptionsCard", new Vector2(-1, 126f), padding: 18f);
        ImGui.TextColored(UiTheme.TextSecondary, "Ресурсы самой карты");
        ImGui.Spacing();
        bool useMapSkin = _settings.UseBeatmapSkin;
        if (ImGui.Checkbox("Использовать скин карты (если есть в папке карты)", ref useMapSkin))
        {
            _settings.UseBeatmapSkin = useMapSkin;
            _settings.Save();
        }
        bool useMapHs = _settings.UseBeatmapHitsounds;
        if (ImGui.Checkbox("Использовать хитсаунды карты", ref useMapHs))
        {
            _settings.UseBeatmapHitsounds = useMapHs;
            _settings.Save();
        }
        UiTheme.EndCard();
    }

    private void DrawVideoSection()
    {
        UiTheme.SectionTitle("Параметры видео и экспорта", _fonts);

        // Card 1: Resolution & FPS chips
        UiTheme.BeginCard("##ResFpsCard", new Vector2(-1, _resPresetIndex == 4 ? 228f : 182f), padding: 18f);
        ImGui.TextColored(UiTheme.TextSecondary, "Разрешение");
        ImGui.Spacing();
        for (int i = 0; i < ResPresets.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (UiTheme.ChipButton(ResPresets[i].Label, _resPresetIndex == i, 108f))
            {
                _resPresetIndex = i;
                if (i < 4)
                {
                    _settings.VideoWidth = ResPresets[i].W;
                    _settings.VideoHeight = ResPresets[i].H;
                    _settings.Save();
                }
            }
        }
        if (_resPresetIndex == 4)
        {
            ImGui.Spacing();
            int w = _settings.VideoWidth, h = _settings.VideoHeight;
            ImGui.SetNextItemWidth(130);
            if (ImGui.InputInt("Ширина", ref w)) { _settings.VideoWidth = Math.Clamp(w, 320, 7680); _settings.Save(); }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            if (ImGui.InputInt("Высота", ref h)) { _settings.VideoHeight = Math.Clamp(h, 240, 4320); _settings.Save(); }
        }

        ImGui.Spacing();
        ImGui.TextColored(UiTheme.TextSecondary, "Частота кадров (FPS)");
        ImGui.Spacing();
        for (int i = 0; i < FpsPresets.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            int f = FpsPresets[i];
            if (UiTheme.ChipButton($"{f} FPS", _settings.Fps == f, 108f))
            {
                _settings.Fps = f;
                _settings.Save();
            }
        }
        UiTheme.EndCard();

        ImGui.Spacing();

        // Card 2: Codec, Quality & Output path
        UiTheme.BeginCard("##CodecCard", new Vector2(-1, 250f), padding: 18f);
        ImGui.TextColored(UiTheme.TextSecondary, "Кодек и качество");
        ImGui.Spacing();

        var codecOptions = new (string Label, VideoCodecType Type)[]
        {
            ("Авто (NVENC)", VideoCodecType.AutoNvenc),
            ("NVENC H.264", VideoCodecType.H264Nvenc),
            ("NVENC HEVC", VideoCodecType.HevcNvenc),
            ("CPU x264", VideoCodecType.LibX264)
        };
        for (int i = 0; i < codecOptions.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (UiTheme.ChipButton(codecOptions[i].Label, _settings.Codec == codecOptions[i].Type, 134f))
            {
                _settings.Codec = codecOptions[i].Type;
                _settings.Save();
            }
        }

        ImGui.Spacing();
        int cq = _settings.Quality;
        ImGui.SetNextItemWidth(320f);
        if (ImGui.SliderInt("Качество CQ/CRF (меньше = выше битрейт)", ref cq, 12, 32))
        {
            _settings.Quality = cq;
            _settings.Save();
        }

        ImGui.Spacing();
        string outDir = _settings.OutputFolder;
        ImGui.SetNextItemWidth(MathF.Max(260f, ImGui.GetContentRegionAvail().X - 165f));
        if (ImGui.InputText("Папка", ref outDir, 512))
        {
            _settings.OutputFolder = outDir;
            _settings.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button("Выбрать...", new Vector2(106, 0)))
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _settings.OutputFolder };
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                _settings.OutputFolder = dlg.SelectedPath;
                _settings.Save();
            }
        }
        ImGui.SetNextItemWidth(MathF.Max(260f, ImGui.GetContentRegionAvail().X - 165f));
        ImGui.InputText("Файл", ref _outputFileName, 256);
        UiTheme.EndCard();
    }

    private void DrawVisualsSection()
    {
        UiTheme.SectionTitle("Внешний вид, звук и HUD", _fonts);

        float halfW = (ImGui.GetContentRegionAvail().X - 12f) * 0.5f;

        // Top-left card: Playfield visuals
        UiTheme.BeginCard("##PlayfieldCard", new Vector2(halfW, 206f), padding: 16f);
        ImGui.TextColored(UiTheme.TextSecondary, "Игровое поле");
        ImGui.Spacing();

        float dim = _settings.BackgroundDim * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##Dim", ref dim, 0f, 100f, "Затемнение фона: %.0f%%")) { _settings.BackgroundDim = dim / 100f; _settings.Save(); }

        float cSz = _settings.CursorSize;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##CursorSz", ref cSz, 0.5f, 2.0f, "Размер курсора: %.2fx")) { _settings.CursorSize = cSz; _settings.Save(); }

        float trail = _settings.CursorTrailLength;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##Trail", ref trail, 0f, 2.0f, "Длина следа: %.2fx")) { _settings.CursorTrailLength = trail; _settings.Save(); }

        bool snake = _settings.SnakingSliders;
        if (ImGui.Checkbox("Snaking слайдеры", ref snake)) { _settings.SnakingSliders = snake; _settings.Save(); }
        UiTheme.EndCard();

        ImGui.SameLine();

        // Top-right card: Audio volumes + Profile defaults
        UiTheme.BeginCard("##AudioCard", new Vector2(0, 206f), padding: 16f);
        UiTheme.Text(UiTheme.TextSecondary, "Звук и профиль по умолчанию");
        ImGui.Spacing();

        float mus = _settings.MusicVolume * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##MusicVol", ref mus, 0f, 100f, "Громкость музыки: %.0f%%")) { _settings.MusicVolume = mus / 100f; _settings.Save(); }

        float hs = _settings.HitsoundVolume * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##HsVol", ref hs, 0f, 100f, "Громкость хитсаундов: %.0f%%")) { _settings.HitsoundVolume = hs / 100f; _settings.Save(); }

        ImGui.Spacing();
        if (UiTheme.SecondaryButton("Сохранить всё по умолчанию", new Vector2(230f, 30f)))
        {
            SaveAllAsDefaults();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!_hasUserDefaults);
        if (ImGui.Button("Загрузить мои", new Vector2(130f, 30f)))
        {
            if (_settings.ApplyUserDefaults())
            {
                _settings.Save();
                SyncPresetIndicesFromSettings();
                _osuPathInput = _settings.OsuPath;
                _statusMessage = "Загружены ваши сохранённые настройки по умолчанию.";
            }
        }
        ImGui.EndDisabled();

        ImGui.Spacing();
        if (ImGui.Button("Заводские (90% / 70% / 50%)", new Vector2(230f, 28f)))
        {
            _settings.ResetToFactoryDefaults();
            _settings.Save();
            SyncPresetIndicesFromSettings();
            _statusMessage = "Сброшено к заводским настройкам (фон 90%, музыка 70%, хитсаунды 50%).";
        }
        UiTheme.EndCard();

        ImGui.Spacing();

        // Bottom card: HUD toggles in 2 neat columns
        UiTheme.BeginCard("##HudCard", new Vector2(-1, 224f), padding: 16f);
        ImGui.TextColored(UiTheme.TextSecondary, "Элементы HUD");
        ImGui.Spacing();

        CheckboxSetting("Показывать HUD целиком", () => _settings.ShowHud, v => _settings.ShowHud = v);
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.BeginDisabled(!_settings.ShowHud);
        if (ImGui.BeginTable("##HudGrid", 3, ImGuiTableFlags.None))
        {
            ImGui.TableNextColumn();
            CheckboxSetting("Счёт", () => _settings.ShowScore, v => _settings.ShowScore = v);
            CheckboxSetting("Комбо", () => _settings.ShowCombo, v => _settings.ShowCombo = v);
            CheckboxSetting("Точность", () => _settings.ShowAccuracy, v => _settings.ShowAccuracy = v);
            CheckboxSetting("HP-бар", () => _settings.ShowHpBar, v => _settings.ShowHpBar = v);

            ImGui.TableNextColumn();
            CheckboxSetting("Hit Error Meter", () => _settings.ShowHitError, v => _settings.ShowHitError = v);
            CheckboxSetting("Нажатия клавиш", () => _settings.ShowKeyOverlay, v => _settings.ShowKeyOverlay = v);
            CheckboxSetting("Live PP", () => _settings.ShowLivePp, v => _settings.ShowLivePp = v);

            ImGui.TableNextColumn();
            CheckboxSetting("Моды", () => _settings.ShowMods, v => _settings.ShowMods = v);
            CheckboxSetting("Имя игрока и карты", () => _settings.ShowPlayerName, v => _settings.ShowPlayerName = v);
            CheckboxSetting("Прогресс-бар", () => _settings.ShowProgressBar, v => _settings.ShowProgressBar = v);

            ImGui.EndTable();
        }
        ImGui.EndDisabled();
        UiTheme.EndCard();
    }

    private void CheckboxSetting(string label, Func<bool> get, Action<bool> set)
    {
        bool v = get();
        if (ImGui.Checkbox(label, ref v))
        {
            set(v);
            _settings.Save();
        }
    }

    private void DrawExportModal()
    {
        ImGui.OpenPopup("Рендер видео");
        var center = ImGui.GetMainViewport().GetCenter();
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(520, 225), ImGuiCond.Appearing);
        bool open = true;
        if (ImGui.BeginPopupModal("Рендер видео", ref open, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove))
        {
            var exp = _exporter!;
            if (!exp.IsCompleted && !exp.IsCancelled)
            {
                ImGui.TextColored(UiTheme.TextSecondary, $"Кодек: {exp.CodecUsed}  ·  {exp.Width}×{exp.Height} @ {exp.Fps} FPS");
                ImGui.Spacing();
                ImGui.ProgressBar((float)exp.Progress, new Vector2(-1, 26),
                    $"{exp.CurrentFrame} / {exp.TotalFrames}  ({exp.Progress * 100:0.0}%)");
                ImGui.Spacing();
                ImGui.TextColored(UiTheme.AccentCyan, $"Скорость: {exp.RenderFps:0.0} fps   ·   Осталось: {TimeSpan.FromSeconds(exp.EtaSeconds):mm\\:ss}");
                ImGui.Spacing();
                if (ImGui.Button("Отмена", new Vector2(140, 34)))
                {
                    exp.Cancel();
                    CleanupExport(deletePartial: true);
                }
            }
            else if (!string.IsNullOrEmpty(exp.ErrorMessage))
            {
                ImGui.TextColored(UiTheme.AccentRed, $"Ошибка: {exp.ErrorMessage}");
                ImGui.Spacing();
                if (ImGui.Button("Закрыть", new Vector2(120, 34)))
                    CleanupExport(deletePartial: false);
            }
            else
            {
                ImGui.TextColored(UiTheme.AccentGreen, $"Готово за {exp.ElapsedSeconds:0.1} с! ({exp.RenderFps:0.1} fps)");
                ImGui.Spacing();
                ImGui.TextWrapped(exp.OutputPath);
                ImGui.Spacing();
                if (UiTheme.PrimaryButton("Открыть видео", new Vector2(150, 34)))
                    Process.Start(new ProcessStartInfo(exp.OutputPath) { UseShellExecute = true });
                ImGui.SameLine();
                if (UiTheme.SecondaryButton("Открыть папку", new Vector2(150, 34)))
                    Process.Start("explorer.exe", $"/select,\"{exp.OutputPath}\"");
                ImGui.SameLine();
                if (ImGui.Button("Закрыть", new Vector2(110, 34)))
                    CleanupExport(deletePartial: false);
            }
            ImGui.EndPopup();
        }
    }

    private void StartSessionAsync(bool export)
    {
        if (_selectedReplay == null || string.IsNullOrEmpty(_selectedReplayBeatmapPath)) return;
        _mode = AppMode.Preparing;
        _pendingActionIsExport = export;
        _prepareStatus = "Загрузка карты, симуляция попаданий, расчёт PP и сведение звука...";
        _errorMessage = string.Empty;

        var replay = _selectedReplay;
        var mapPath = _selectedReplayBeatmapPath;
        var skinDir = string.IsNullOrEmpty(_settings.SelectedSkin) || string.IsNullOrEmpty(_settings.OsuPath)
            ? null
            : Path.Combine(_settings.OsuPath, "Skins", _settings.SelectedSkin);

        Task.Run(() =>
        {
            var map = BeatmapParser.ParseFile(mapPath);
            var diff = DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
            var sim = HitSimulator.Simulate(map, replay, diff);
            PpTimeline.PopulatePp(map, replay.Mods, sim);
            var skinData = SkinLoader.LoadSkin(skinDir, map.DirectoryPath, _settings.UseBeatmapSkin);
            var audio = AudioMixer.Mix(map, sim, replay.Mods, diff.PreemptMs, skinDir,
                _settings.MusicVolume, _settings.HitsoundVolume, _settings.UseBeatmapHitsounds);

            return new PreparedSession
            {
                Map = map,
                Replay = replay,
                Difficulty = diff,
                Simulation = sim,
                SkinData = skinData,
                Audio = audio
            };
        }).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                lock (this) _pendingPrepared = t.Result;
            }
            else
            {
                _errorMessage = t.Exception?.GetBaseException().Message ?? "Ошибка подготовки сессии";
                _mode = AppMode.Launcher;
            }
        });
    }

    public void PumpPendingActivation()
    {
        // Upload beatmap cover thumbnail on GL thread when ready
        string? pendingBg;
        lock (this)
        {
            pendingBg = _pendingCardBgImagePath;
            _pendingCardBgImagePath = null;
        }
        if (pendingBg != null)
        {
            _cardBgTexture?.Dispose();
            _cardBgTexture = pendingBg.Length > 0 ? GlTexture.TryFromImageFile(_gl, pendingBg) : null;
        }

        PreparedSession? session;
        lock (this)
        {
            session = _pendingPrepared;
            _pendingPrepared = null;
        }
        if (session == null) return;

        _activeSkinRes?.Dispose();
        _activeSkinRes = new SkinResources(_gl, session.SkinData);
        _activeSession = session;

        _scene.LoadSession(
            session.Map,
            session.Replay,
            session.Difficulty,
            session.Simulation,
            _activeSkinRes,
            _settings,
            session.Audio.StartBeatmapMs,
            session.Audio.EndBeatmapMs);

        if (_pendingActionIsExport)
        {
            string fileName = string.IsNullOrWhiteSpace(_outputFileName) ? "render.mp4" : _outputFileName;
            if (!fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) fileName += ".mp4";
            string outPath = Path.Combine(_settings.OutputFolder, fileName);
            _lastExportedFile = outPath;
            _window.VSync = false;
            _exporter = new VideoExporter(
                _gl, _scene, session.Audio,
                _settings.VideoWidth, _settings.VideoHeight, _settings.Fps,
                _settings.Codec, _settings.Quality, outPath);
            _mode = AppMode.Exporting;
        }
        else
        {
            _previewPlayer?.Dispose();
            _previewPlayer = new PreviewPlayer(session.Audio);
            _previewPlayer.Play();
            _mode = AppMode.Preview;
        }
    }

    private void ExitPreview()
    {
        _previewPlayer?.Dispose();
        _previewPlayer = null;
        _mode = AppMode.Launcher;
    }

    private void CleanupExport(bool deletePartial)
    {
        _exporter?.Dispose();
        _exporter = null;
        _window.VSync = true;
        if (deletePartial && !string.IsNullOrEmpty(_lastExportedFile) && File.Exists(_lastExportedFile))
        {
            try { File.Delete(_lastExportedFile); } catch { }
        }
        _mode = AppMode.Launcher;
    }

    public void Dispose()
    {
        _cardBgTexture?.Dispose();
        _previewPlayer?.Dispose();
        _exporter?.Dispose();
        _activeSkinRes?.Dispose();
        _scene.Dispose();
    }
}
