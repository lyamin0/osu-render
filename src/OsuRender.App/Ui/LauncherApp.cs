using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Windows.Forms;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.OpenGL.Extensions.ImGui;
using Silk.NET.Windowing;
using OsuRender.App.Export;
using OsuRender.App.Graphics;
using OsuRender.App.Preview;
using OsuRender.App.Scene;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Difficulty;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;
using OsuRender.Core.Skinning;
using OsuRender.Core.Updates;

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

    private enum ReplaySortMode
    {
        DateDesc,
        AccuracyDesc,
        StarsDesc,
        TitleAsc
    }

    private sealed record RenderQueueItem(
        string ReplayPath,
        string BeatmapPath,
        string DisplayLabel,
        string OutputPath,
        double StartOffsetRealSec,
        double? MaxDurationRealSec,
        AppSettings Settings,
        Cut[] Cuts);

    private sealed class PreparedSession
    {
        public required string CacheKey { get; init; }
        public required AppSettings Settings { get; init; }
        public required Cut[] Cuts { get; init; }
        public EditTimeline? Edit { get; init; }
        public required Beatmap Map { get; init; }
        public required Replay Replay { get; init; }
        public required BeatmapDifficulty Difficulty { get; init; }
        public required SimulationResult Simulation { get; init; }
        public required SkinData SkinData { get; init; }
        public required MixedAudio Audio { get; init; }
        public string? TempWavPath { get; init; }
        public string? ResolvedCodec { get; init; }
        public int VideoWidth { get; init; }
        public int VideoHeight { get; init; }
        public int Fps { get; init; }
        public VideoCodecType Codec { get; init; }
        public int Quality { get; init; }
        public int MotionBlurSamples { get; init; }
        public string? OutputPath { get; init; }
        public double StartOffsetRealSec { get; init; }
        public double? MaxDurationRealSec { get; init; }
    }

    private sealed class ActionProgress<T> : IProgress<T>
    {
        private readonly Action<T> _callback;
        public ActionProgress(Action<T> callback) => _callback = callback;
        public void Report(T value) => _callback(value);
    }

    private readonly IWindow _window;
    private readonly GL _gl;
    private readonly AppSettings _settings;
    private readonly PlayfieldScene _scene;
    private readonly UiFonts? _fonts;
    private readonly object _sync = new();
    private readonly ConcurrentQueue<Action> _uiActions = new();

    private AppMode _mode = AppMode.Launcher;
    private NavSection _activeSection = NavSection.Replays;
    private bool _pendingActionIsExport;
    private string _prepareStatus = string.Empty;
    private string _statusMessage = string.Empty;
    private string _errorMessage = string.Empty;
    private bool _statusIsLibraryReady;

    private OsuLibrary _library = new();
    private bool _libraryLoading;
    private bool _libraryLoaded;
    private string _osuPathInput = string.Empty;
    private string _replayFilter = string.Empty;
    private ReplaySortMode _replaySort = ReplaySortMode.DateDesc;
    private readonly List<int> _filteredReplayIndices = new();
    private string _cachedReplayFilter = "\0";
    private ReplaySortMode _cachedReplaySort = (ReplaySortMode)(-1);
    private int _libraryRevision;
    private int _builtReplayRevision = -1;

    private readonly List<RenderQueueItem> _renderQueue = new();
    private readonly Queue<RenderQueueItem> _activeQueueRun = new();
    private bool _isRenderingQueue;
    private int _queueCurrentIndex;
    private int _queueTotalCount;
    private ClipEditor? _clipEditor;
    private StudioPanel? _studio;
    private Cut[] _montage = [];
    private GlFramebuffer? _previewTarget;

    private readonly Dictionary<string, string> _droppedBeatmapsByMd5 = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _droppedTitlesByMd5 = new(StringComparer.OrdinalIgnoreCase);
    private Replay? _selectedReplay;
    private string? _selectedReplayBeatmapPath;
    private bool _selectedBeatmapExists;
    private int _selectionSeq;
    private volatile bool _selectionLoading;
    private string _selectedReplayTitle = string.Empty;
    private double _selectedReplayStars;
    private double _selectedReplayPp;
    private double _selectedReplayDurationSec;
    private int _selectedReplayIndex = -1;

    // Preview thumbnail of the currently selected beatmap's background
    private GlTexture? _cardBgTexture;
    private string _cardBgLoadedMapPath = string.Empty;
    private string? _pendingCardBgImagePath;

    private string _outputFileName = "render.mp4";
    private bool _trimEnabled;
    private double _trimStartSec;
    private double _trimEndSec;
    private volatile bool _findingHighlight;
    private int _resPresetIndex = 1; // 1080p
    private string? _userDefaultSkin;
    private bool _hasUserDefaults;

    // Auto-updater state
    private volatile UpdateInfo? _availableUpdate;
    private volatile bool _updateDismissed;
    private volatile bool _checkingUpdates;
    private volatile bool _downloadingUpdate;
    private long _updateDownloadedBytes;
    private long _updateTotalBytes;
    private string _updateError = string.Empty;
    private CancellationTokenSource? _updateCts;
    private string? _pendingInstallerPath;

    private PreparedSession? _activeSession;
    private SkinResources? _activeSkinRes;
    private PreviewPlayer? _previewPlayer;
    private IWindow? _previewWindow;
    private GL? _previewGl;
    private IInputContext? _previewInput;
    private ImGuiController? _previewImgui;
    private PlayfieldScene? _previewScene;
    private SkinResources? _previewSkinRes;
    private bool _previewCloseRequested;
    private VideoExporter? _exporter;
    private string _lastExportedFile = string.Empty;
    private bool _recordedExportSuccess;
    private PreparedSession? _pendingPrepared;

    public bool IsLibraryReady => _libraryLoaded && !_libraryLoading && !_selectionLoading;
    public bool IsPreviewOpen => _previewWindow != null && !_previewCloseRequested;
    public bool IsExporting => _mode == AppMode.Exporting && _exporter != null;

    private static readonly (string Label, int W, int H)[] FixedResPresets =
    {
        ("720p", 1280, 720),
        ("1080p", 1920, 1080),
        ("1440p", 2560, 1440),
        ("4K", 3840, 2160)
    };

    private static readonly int[] FpsPresets = { 30, 60, 120, 144, 240 };

    public LauncherApp(
        IWindow window,
        GL gl,
        IInputContext input,
        AppSettings settings,
        UiFonts? fonts = null,
        string? initialTab = null,
        bool isHeadless = false)
    {
        _window = window;
        _gl = gl;
        _settings = settings;
        _fonts = fonts;
        _scene = new PlayfieldScene(gl, window.FramebufferSize.X, window.FramebufferSize.Y);

        L10n.SetLanguage(_settings.UiLanguage);
        _activeSection = ParseInitialTab(initialTab);

        SyncPresetIndicesFromSettings();
        RefreshUserDefaultsCache();

        _window.FileDrop += OnFileDrop;

        string detected = OsuLibrary.DetectOsuPath(_settings.OsuPath);
        _settings.OsuPath = detected;
        _osuPathInput = detected;
        if (!string.IsNullOrEmpty(detected))
            ReloadLibraryAsync(detected);
        else
            _libraryLoaded = true;

        if (_settings.CheckUpdatesOnStartup && !isHeadless)
            StartUpdateCheck(manual: false);
    }

    private static NavSection ParseInitialTab(string? tab)
    {
        if (string.IsNullOrWhiteSpace(tab)) return NavSection.Replays;
        return tab.Trim().ToLowerInvariant() switch
        {
            "skin" => NavSection.Skin,
            "video" => NavSection.Video,
            "visuals" => NavSection.Visuals,
            _ => NavSection.Replays
        };
    }

    private void SetStatus(string msg, bool isLibraryReady = false)
    {
        _statusMessage = msg;
        _statusIsLibraryReady = isLibraryReady;
    }

    private void SwitchLanguage(string lang)
    {
        if (string.Equals(_settings.UiLanguage, lang, StringComparison.OrdinalIgnoreCase))
            return;

        _settings.UiLanguage = lang;
        _settings.Save();
        L10n.SetLanguage(lang);

        if (_statusIsLibraryReady)
            SetStatus(L10n.StatusLibraryReady(_library.Replays.Count, _library.Skins.Count, _library.BeatmapIndex.Count), isLibraryReady: true);
    }

    private void StartUpdateCheck(bool manual)
    {
        if (_checkingUpdates || _downloadingUpdate) return;
        _checkingUpdates = true;
        _updateError = string.Empty;

        string currentVer = Program.CurrentVersion;
        Task.Run(() => AppUpdater.CheckForUpdateAsync(currentVer)).ContinueWith(t =>
        {
            _uiActions.Enqueue(() =>
            {
                _checkingUpdates = false;
                if (t.IsCompletedSuccessfully)
                {
                    var info = t.Result;
                    if (info != null)
                    {
                        _availableUpdate = info;
                        _updateDismissed = false;
                    }
                    else if (manual)
                    {
                        SetStatus(L10n.UpdateUpToDate(currentVer));
                    }
                }
                else if (manual)
                {
                    _errorMessage = L10n.UpdateCheckFailed;
                }
            });
        });
    }

    private void StartUpdateDownload(UpdateInfo info)
    {
        if (_downloadingUpdate) return;
        _downloadingUpdate = true;
        _updateError = string.Empty;
        _errorMessage = string.Empty;
        Interlocked.Exchange(ref _updateDownloadedBytes, 0);
        Interlocked.Exchange(ref _updateTotalBytes, info.AssetSizeBytes);

        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        var progress = new ActionProgress<(long Downloaded, long Total)>(p =>
        {
            Interlocked.Exchange(ref _updateDownloadedBytes, p.Downloaded);
            if (p.Total > 0)
                Interlocked.Exchange(ref _updateTotalBytes, p.Total);
        });

        Task.Run(() => AppUpdater.DownloadInstallerAsync(info, progress, ct), ct).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                Interlocked.Exchange(ref _pendingInstallerPath, t.Result);
                _uiActions.Enqueue(() => SetStatus(L10n.UpdateLaunchingInstaller));
            }
            else if (t.IsCanceled || t.Exception?.GetBaseException() is OperationCanceledException)
            {
                _uiActions.Enqueue(() =>
                {
                    _downloadingUpdate = false;
                    SetStatus(L10n.UpdateCancelled);
                });
            }
            else
            {
                string errMsg = t.Exception?.GetBaseException().Message ?? L10n.UnknownError;
                _uiActions.Enqueue(() =>
                {
                    _downloadingUpdate = false;
                    _updateError = L10n.UpdateDownloadFailed(errMsg);
                    _errorMessage = _updateError;
                });
            }
        });
    }

    private void SyncPresetIndicesFromSettings()
    {
        _resPresetIndex = FixedResPresets.Length; // Custom
        for (int i = 0; i < FixedResPresets.Length; i++)
        {
            if (FixedResPresets[i].W == _settings.VideoWidth && FixedResPresets[i].H == _settings.VideoHeight)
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
        bool scanAutosaved = _settings.ScanAutosavedReplays;
        SetStatus(L10n.StatusScanningLibrary);
        Task.Run(() =>
        {
            var lib = new OsuLibrary();
            lib.Load(osuPath, scanAutosaved);
            return lib;
        }).ContinueWith(t =>
        {
            _uiActions.Enqueue(() =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    _library = t.Result;
                    _libraryRevision++;
                    SetStatus(
                        L10n.StatusLibraryReady(_library.Replays.Count, _library.Skins.Count, _library.BeatmapIndex.Count),
                        isLibraryReady: true);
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
                    _errorMessage = t.Exception?.GetBaseException().Message ?? L10n.ErrLibraryLoad;
                }
                _libraryLoading = false;
                _libraryLoaded = true;
            });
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

        if (ext == ".osr")
        {
            int seq = ++_selectionSeq;
            _selectionLoading = true;
            SetStatus(L10n.StatusPreparingSession);
            Task.Run(() => ReplayParser.ParseFile(path)).ContinueWith(t =>
            {
                _uiActions.Enqueue(() =>
                {
                    if (seq != _selectionSeq) return;
                    _selectionLoading = false;
                    if (!t.IsCompletedSuccessfully)
                    {
                        _errorMessage = L10n.ErrFileRead(t.Exception?.GetBaseException().Message ?? "Error");
                        return;
                    }
                    var replay = t.Result;
                    if (replay.GameMode != 0)
                    {
                        _errorMessage = L10n.ErrOnlyStandard;
                        return;
                    }
                    SelectReplay(replay);
                    _selectedReplayIndex = -1;
                    ResolveSelectedReplayBeatmap();
                    SetStatus(L10n.StatusReplayLoaded(Path.GetFileName(path)));
                });
            });
        }
        else if (ext == ".osz")
        {
            SetStatus(L10n.StatusPreparingSession);
            string cacheRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OsuRender", "osz_cache");
            Task.Run(() => BeatmapParser.ExtractAndParseOsz(path, cacheRoot)).ContinueWith(t =>
            {
                _uiActions.Enqueue(() =>
                {
                    if (!t.IsCompletedSuccessfully)
                    {
                        _errorMessage = L10n.ErrFileRead(t.Exception?.GetBaseException().Message ?? "Error");
                        return;
                    }
                    var maps = t.Result;
                    foreach (var m in maps)
                    {
                        _droppedBeatmapsByMd5[m.Md5Hash] = m.FilePath;
                        _droppedTitlesByMd5[m.Md5Hash] = m.DisplayTitle;
                    }
                    SetStatus(L10n.StatusOszExtracted(maps.Count));
                    if (_selectedReplay != null)
                        ResolveSelectedReplayBeatmap();
                });
            });
        }
        else if (ext == ".osu")
        {
            Task.Run(() => BeatmapParser.ParseFile(path)).ContinueWith(t =>
            {
                _uiActions.Enqueue(() =>
                {
                    if (!t.IsCompletedSuccessfully)
                    {
                        _errorMessage = L10n.ErrFileRead(t.Exception?.GetBaseException().Message ?? "Error");
                        return;
                    }
                    var m = t.Result;
                    _droppedBeatmapsByMd5[m.Md5Hash] = m.FilePath;
                    _droppedTitlesByMd5[m.Md5Hash] = m.DisplayTitle;
                    SetStatus(L10n.StatusBeatmapLoaded(m.DisplayTitle));
                    if (_selectedReplay != null)
                        ResolveSelectedReplayBeatmap();
                });
            });
        }
    }

    private void SelectReplayFromLibrary(int index)
    {
        if (index < 0 || index >= _library.Replays.Count) return;
        if (IsPreviewOpen && !_selectionLoading && index == _selectedReplayIndex && _selectedReplay != null &&
            string.Equals(_selectedReplay.FilePath, _library.Replays[index].FilePath, StringComparison.OrdinalIgnoreCase))
            return;
        _selectedReplayIndex = index;
        var entry = _library.Replays[index];
        int seq = ++_selectionSeq;
        _selectionLoading = true;
        _selectedReplayTitle = entry.BeatmapTitle;
        SetSelectedBeatmapPath(entry.BeatmapPath);
        _selectedReplayStars = entry.StarRating;
        _selectedReplayPp = 0.0;
        _selectedReplayDurationSec = 0.0;

        Task.Run(() => ReplayParser.ParseFile(entry.FilePath)).ContinueWith(t =>
        {
            _uiActions.Enqueue(() =>
            {
                if (seq != _selectionSeq) return;
                _selectionLoading = false;
                if (!t.IsCompletedSuccessfully)
                {
                    _errorMessage = L10n.ErrFileRead(t.Exception?.GetBaseException().Message ?? "Error");
                    _selectedReplay = null;
                    _trimEnabled = false;
                    return;
                }
                SelectReplay(t.Result);
                if (!_selectedBeatmapExists)
                    ResolveSelectedReplayBeatmap();
                else if (_selectedReplayBeatmapPath != null)
                    QueueSelectedReplayMetricsCalc(_selectedReplayBeatmapPath, t.Result);
                QueueCardBackgroundLoad(_selectedReplayBeatmapPath);
                UpdateDefaultOutputName();
            });
        });
    }

    private void SelectReplay(Replay replay)
    {
        _errorMessage = string.Empty;
        if (!string.Equals(_selectedReplay?.FilePath, replay.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _trimEnabled = false;
            _trimStartSec = _trimEndSec = 0;
            _montage = [];
        }
        _selectedReplay = replay;
    }

    private void SetSelectedBeatmapPath(string? path)
    {
        _selectedReplayBeatmapPath = path;
        _selectedBeatmapExists = !string.IsNullOrEmpty(path) && File.Exists(path);
    }

    private void ResolveSelectedReplayBeatmap()
    {
        if (_selectedReplay == null) return;
        string md5 = _selectedReplay.BeatmapMd5;
        _selectedReplayStars = 0.0;
        _selectedReplayPp = 0.0;
        _selectedReplayDurationSec = 0.0;

        if (_droppedBeatmapsByMd5.TryGetValue(md5, out var dropped))
        {
            SetSelectedBeatmapPath(dropped);
            _selectedReplayTitle = _droppedTitlesByMd5.TryGetValue(md5, out var title) ? title : Path.GetFileNameWithoutExtension(dropped);
            QueueSelectedReplayMetricsCalc(dropped, _selectedReplay);
        }
        else
        {
            string? libPath = _library.FindBeatmapFileByMd5(md5);
            SetSelectedBeatmapPath(libPath);
            if (libPath != null && _library.BeatmapIndex.TryGetValue(md5, out var entry))
            {
                _selectedReplayTitle = $"{entry.Artist} - {entry.Title} [{entry.Difficulty}]";
                _selectedReplayStars = entry.GetStarRating(_selectedReplay.Mods);
                QueueSelectedReplayMetricsCalc(libPath, _selectedReplay);
            }
            else
                _selectedReplayTitle = L10n.BeatmapNotFoundMd5(md5);
        }
        QueueCardBackgroundLoad(_selectedReplayBeatmapPath);
        UpdateDefaultOutputName();
    }

    private void QueueSelectedReplayMetricsCalc(string mapPath, Replay replay)
    {
        if (string.IsNullOrEmpty(mapPath) || !File.Exists(mapPath)) return;
        string capturedPath = mapPath;
        Replay capturedReplay = replay;
        Task.Run(() =>
        {
            try
            {
                var map = BeatmapParser.ParseFile(capturedPath);
                var diff = DifficultyMods.PrepareBeatmapForMods(map, capturedReplay.Mods);
                var attrs = OsuDifficultyCalculator.Calculate(map, capturedReplay.Mods);
                var perf = OsuPerformanceCalculator.Calculate(
                    attrs, map, capturedReplay.Mods,
                    capturedReplay.Count300, capturedReplay.Count100, capturedReplay.Count50, capturedReplay.CountMiss,
                    capturedReplay.MaxCombo, legacyTotalScore: capturedReplay.TotalScore);

                double firstMs = map.HitObjects.Count > 0 ? Math.Min(0.0, map.HitObjects[0].Time - diff.PreemptMs - 500.0) : 0.0;
                double mapEndMs = map.HitObjects.Count > 0 ? map.HitObjects[^1].EndTime : 0.0;
                double endMs = capturedReplay.Frames.Count > 0 && capturedReplay.Frames[^1].Time < mapEndMs - 1500.0
                    ? Math.Max(firstMs + 1000.0 * diff.ClockRate, capturedReplay.Frames[^1].Time)
                    : mapEndMs;
                double durSec = Math.Max(0.0, (endMs - firstMs) / Math.Max(0.25, diff.ClockRate) / 1000.0);

                _uiActions.Enqueue(() =>
                {
                    if (_selectedReplayBeatmapPath == capturedPath && ReferenceEquals(_selectedReplay, capturedReplay))
                    {
                        if (_selectedReplayStars <= 0.0)
                            _selectedReplayStars = attrs.StarRating;
                        _selectedReplayPp = perf.Total;
                        _selectedReplayDurationSec = durSec;
                    }
                });
            }
            catch { }
        });
    }

    private void QueueCardBackgroundLoad(string? mapPath)
    {
        if (string.IsNullOrEmpty(mapPath) || !File.Exists(mapPath))
        {
            lock (_sync) _pendingCardBgImagePath = string.Empty;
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
                lock (_sync) _pendingCardBgImagePath = bg ?? string.Empty;
            }
            catch
            {
                lock (_sync) _pendingCardBgImagePath = string.Empty;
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
        if (key is Key.Escape or Key.X)
            ExitPreview();
        else if (key == Key.Enter)
            ApplyPreviewClip();
        else
            _clipEditor?.HandleKey(key);
    }

    private void ApplyPreviewClip()
    {
        if (_clipEditor == null || _activeSession == null) return;
        // The launcher stays interactive while the separate preview window is open.
        if (_selectionLoading || !ReferenceEquals(_activeSession.Replay, _selectedReplay)
            || !string.Equals(_activeSession.Map.FilePath, _selectedReplayBeatmapPath, StringComparison.OrdinalIgnoreCase))
        {
            _errorMessage = L10n.ClipChanged;
        }
        else
        {
            var range = _clipEditor.Range;
            _montage = _clipEditor.Selected.ToArray();
            _settings.Hud = _activeSession.Settings.Hud.Clone();
            _settings.FadeEdges = _activeSession.Settings.FadeEdges;
            _settings.Save();
            _trimEnabled = range.IsTrimmed || _montage.Length > 0;
            _trimStartSec = range.Start;
            _trimEndSec = range.End >= range.Duration ? 0 : range.End;
            _errorMessage = string.Empty;
            SetStatus(L10n.StatusReplayLoaded(Path.GetFileName(_selectedReplay.FilePath)));
        }
        ExitPreview();
    }

    public void RenderFrame(double dt, Action<float> updateImGui, Action renderImGui)
    {
        int w = Math.Max(1, _window.FramebufferSize.X);
        int h = Math.Max(1, _window.FramebufferSize.Y);

        if (_mode == AppMode.Exporting && _exporter != null)
        {
            if (!_exporter.IsCompleted && !_exporter.IsCancelled)
            {
                _exporter.StepBatch(25.0);
            }
            else if (_exporter.IsCompleted && string.IsNullOrEmpty(_exporter.ErrorMessage))
            {
                if (!_recordedExportSuccess)
                {
                    _recordedExportSuccess = true;
                    _settings.AddRecentExport(_exporter.OutputPath);
                    _settings.Save();
                }
                if (_isRenderingQueue && _activeQueueRun.Count > 0)
                {
                    _exporter.Dispose();
                    _exporter = null;
                    StartNextQueueItem();
                }
            }
        }

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.Viewport(0, 0, (uint)w, (uint)h);
        _gl.ClearColor(UiTheme.BgWindow.X, UiTheme.BgWindow.Y, UiTheme.BgWindow.Z, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit);

        updateImGui((float)dt);
        DrawLauncherUi(w, h);
        renderImGui();
    }


    private void OpenPreviewWindow()
    {
        if (_activeSession == null) return;
        if (_previewWindow != null)
        {
            _previewWindow.Focus();
            return;
        }

        var workArea = Screen.PrimaryScreen?.WorkingArea
            ?? new System.Drawing.Rectangle(0, 0, 1600, 900);
        float dpi = UiTheme.Scale <= 0f ? 1f : UiTheme.Scale;
        int previewWidth = (int)MathF.Round(1280f * dpi);
        int previewHeight = (int)MathF.Round(872f * dpi);
        int maxWidth = Math.Max(640, workArea.Width - (int)UiTheme.S(64f));
        int maxHeight = Math.Max(360, workArea.Height - (int)UiTheme.S(96f));
        float fit = MathF.Min(1f, MathF.Min(maxWidth / (float)previewWidth, maxHeight / (float)previewHeight));
        previewWidth = Math.Min(maxWidth, Math.Max(820, (int)MathF.Round(previewWidth * fit)));
        previewHeight = Math.Max(360, (int)MathF.Round(previewHeight * fit));

        var options = WindowOptions.Default with
        {
            Size = new Silk.NET.Maths.Vector2D<int>(previewWidth, previewHeight),
            Position = new Silk.NET.Maths.Vector2D<int>(
                workArea.X + (workArea.Width - previewWidth) / 2,
                workArea.Y + (workArea.Height - previewHeight) / 2),
            Title = L10n.PreviewWindowTitle,
            VSync = false,
            IsVisible = true,
            API = _window.API
        };

        var preview = Window.Create(options);
        preview.Load += OnPreviewWindowLoad;
        preview.Render += OnPreviewWindowRender;
        preview.Closing += OnPreviewWindowClosing;
        preview.FramebufferResize += size =>
        {
            if (size.X <= 0 || size.Y <= 0 || _previewGl == null) return;
            try
            {
                preview.GLContext?.MakeCurrent();
                _previewGl.Viewport(0, 0, (uint)size.X, (uint)size.Y);
            }
            finally
            {
                _window.GLContext?.MakeCurrent();
            }
        };

        _previewWindow = preview;
        _previewCloseRequested = false;

        // Creating the preview window switches both the GL and ImGui context. Restore the
        // launcher's contexts so the UI frame that requested the preview can finish drawing.
        nint launcherImGui = ImGui.GetCurrentContext();
        preview.Initialize();
        _window.GLContext?.MakeCurrent();
        ImGui.SetCurrentContext(launcherImGui);
        preview.Focus();
    }

    private unsafe void OnPreviewWindowLoad()
    {
        var window = _previewWindow;
        var session = _activeSession;
        if (window == null || session == null) return;

        _previewGl = window.CreateOpenGL();
        _previewInput = window.CreateInput();

        if (window.Native?.Win32 is { } win32)
            UiTheme.EnableWindowsDarkTitleBar(win32.Hwnd);

        ImGuiController? imgui = null;
        try
        {
            _previewScene = new PlayfieldScene(_previewGl, window.FramebufferSize.X, window.FramebufferSize.Y);
            _previewSkinRes = new SkinResources(_previewGl, session.SkinData);
            _previewScene.LoadSession(
                session.Map,
                session.Replay,
                session.Difficulty,
                session.Simulation,
                _previewSkinRes,
                session.Settings,
                session.Audio.StartBeatmapMs,
                session.Audio.EndBeatmapMs);

            imgui = new ImGuiController(_previewGl, window, _previewInput, onConfigureIO: ConfigurePreviewFonts);
            _previewImgui = imgui;
            ImGui.SetCurrentContext(imgui.Context);
            ImGui.GetIO().NativePtr->IniFilename = null;
            UiTheme.ApplyModernDarkTheme(UiTheme.Scale);

            foreach (var kb in _previewInput.Keyboards)
                kb.KeyDown += OnKeyDown;
        }
        catch
        {
            imgui?.Dispose();
            _previewImgui = null;
            _previewScene?.Dispose();
            _previewScene = null;
            _previewSkinRes?.Dispose();
            _previewSkinRes = null;
            throw;
        }
    }

    private void OnPreviewWindowRender(double dt)
    {
        var window = _previewWindow;
        var scene = _previewScene;
        var imgui = _previewImgui;
        if (window == null || scene == null || imgui == null) return;
        if (window.FramebufferSize.X <= 0 || window.FramebufferSize.Y <= 0)
        {
            _window.GLContext?.MakeCurrent();
            return;
        }

        var editor = _clipEditor;
        var session = _activeSession;
        var gl = _previewGl;
        if (editor == null || session == null || gl == null || _previewCloseRequested)
        {
            _window.GLContext?.MakeCurrent();
            return;
        }

        imgui.MakeCurrent();
        imgui.Update((float)dt);
        double now = editor.Tick();
        var side = _studio!.Draw(ImGui.GetIO().DisplaySize);
        var action = editor.Draw(now);

        // Render into a separate target so the controls never cover the exported composition.
        int width = window.FramebufferSize.X;
        int height = window.FramebufferSize.Y;
        var display = ImGui.GetIO().DisplaySize;
        int panel = (int)Math.Round(ClipEditor.PanelHeight(display) * height / Math.Max(1f, display.Y));
        int header = (int)Math.Round(StudioPanel.Header * height / Math.Max(1, display.Y));
        int available = Math.Max(1, height - panel - header);
        int canvasWidth = Math.Max(1, width - (int)Math.Round(side * width / Math.Max(1, display.X)));
        double fit = Math.Min(canvasWidth / (double)session.VideoWidth, available / (double)session.VideoHeight);
        int w = Math.Max(1, (int)Math.Round(session.VideoWidth * fit));
        int h = Math.Max(1, (int)Math.Round(session.VideoHeight * fit));
        if (_previewTarget == null || _previewTarget.Width != w || _previewTarget.Height != h)
        {
            _previewTarget?.Dispose();
            _previewTarget = new GlFramebuffer(gl, w, h);
        }
        scene.Draw(session.Audio.BeatmapTimeFromRealSeconds(now), _previewTarget.Fbo, w, h);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        gl.Disable(EnableCap.ScissorTest);
        gl.Viewport(0, 0, (uint)width, (uint)height);
        gl.ClearColor(0.035f, 0.045f, 0.07f, 1f);
        gl.Clear(ClearBufferMask.ColorBufferBit);
        int x = (canvasWidth - w) / 2, y = panel + (available - h) / 2;
        gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _previewTarget.Fbo);
        gl.BlitFramebuffer(0, 0, w, h, x, y, x + w, y + h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
        var units = display / new Vector2(width, height);
        _studio.Overlay(new Vector2(x, height - y - h) * units, new Vector2(w, h) * units, new(w, h));
        imgui.Render();
        _window.GLContext?.MakeCurrent();
        if (action == EditorAction.Apply) ApplyPreviewClip();
        else if (action == EditorAction.Cancel) ExitPreview();
    }

    private void OnPreviewWindowClosing() => ExitPreview();

    public void ProcessPreviewWindow()
    {
        if (_previewCloseRequested)
            ClosePreviewWindow();
    }

    public void RenderPreviewWindow()
    {
        var window = _previewWindow;
        if (window == null || _previewCloseRequested) return;
        window.DoRender();
    }

    private void ClosePreviewWindow()
    {
        var window = _previewWindow;
        if (window == null)
        {
            _previewCloseRequested = false;
            return;
        }

        _previewWindow = null;
        _previewCloseRequested = false;
        _studio = null;
        _clipEditor = null;
        _previewPlayer?.Dispose();
        _previewPlayer = null;

        try { window.GLContext?.MakeCurrent(); } catch { }
        _previewTarget?.Dispose();
        _previewTarget = null;

        _previewImgui?.Dispose();
        _previewImgui = null;
        _previewInput?.Dispose();
        _previewInput = null;
        _previewScene?.Dispose();
        _previewScene = null;
        _previewSkinRes?.Dispose();
        _previewSkinRes = null;
        _previewGl?.Dispose();
        _previewGl = null;

        try { window.Dispose(); } catch { }

        _window.GLContext?.MakeCurrent();
        _mode = AppMode.Launcher;
        _window.Focus();
    }

    private static unsafe void ConfigurePreviewFonts()
    {
        float dpiScale = UiTheme.Scale <= 0f ? 1f : UiTheme.Scale;
        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string semiboldPath = Path.Combine(fontsDir, "seguisb.ttf");
        string regularPath = Path.Combine(fontsDir, "segoeui.ttf");
        string bodyPath = File.Exists(semiboldPath) ? semiboldPath : regularPath;
        if (!File.Exists(bodyPath)) return;

        var io = ImGui.GetIO();
        io.Fonts.Clear();
        var ranges = io.Fonts.GetGlyphRangesCyrillic();
        ImFontConfig* rawCfg = ImGuiNative.ImFontConfig_ImFontConfig();
        try
        {
            var cfg = new ImFontConfigPtr(rawCfg);
            cfg.OversampleH = 3;
            cfg.OversampleV = 1;
            cfg.PixelSnapH = true;
            cfg.RasterizerMultiply = 1.15f;
            cfg.GlyphOffset = new Vector2(0f, -MathF.Round(1f * dpiScale));
            io.Fonts.AddFontFromFileTTF(bodyPath, MathF.Round(18f * dpiScale), cfg, ranges);
        }
        finally
        {
            ImGuiNative.ImFontConfig_destroy(rawCfg);
        }
    }

    private void DrawLauncherUi(int w, int h)
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(io.DisplaySize);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.Begin(
            "##Root",
            ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar();

        float sidebarW = UiTheme.S(236f);
        float footerH = UiTheme.S(74f);
        float mainH = MathF.Max(UiTheme.S(100f), io.DisplaySize.Y - footerH);

        // --- LEFT SIDEBAR ---
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.BgSidebar);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, UiTheme.S(16f, 20f));
        ImGui.BeginChild(
            "##Sidebar",
            new Vector2(sidebarW, io.DisplaySize.Y),
            ImGuiChildFlags.AlwaysUseWindowPadding,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        DrawSidebar(sidebarW, io.DisplaySize.Y);
        ImGui.EndChild();

        // Subtle vertical divider between sidebar and main content
        var dl = ImGui.GetWindowDrawList();
        dl.AddLine(new Vector2(sidebarW, 0), new Vector2(sidebarW, io.DisplaySize.Y), UiTheme.Col32(UiTheme.BorderSubtle), 1f);

        // --- RIGHT AREA (Content + Footer) ---
        ImGui.SetCursorPos(new Vector2(sidebarW + 1f, 0));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.BgWindow);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, UiTheme.S(22f, 18f));
        ImGui.BeginChild("##MainContent", new Vector2(io.DisplaySize.X - sidebarW - 1f, mainH), ImGuiChildFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();

        DrawUpdateBanner();

        switch (_activeSection)
        {
            case NavSection.Replays: DrawReplaySection(); break;
            case NavSection.Skin: DrawSkinSection(); break;
            case NavSection.Video: DrawVideoSection(); break;
            case NavSection.Visuals: DrawVisualsSection(); break;
        }

        ImGui.EndChild();

        // --- BOTTOM FOOTER ---
        ImGui.SetCursorPos(new Vector2(sidebarW + 1f, mainH));
        dl.AddLine(new Vector2(sidebarW, mainH), new Vector2(io.DisplaySize.X, mainH), UiTheme.Col32(UiTheme.BorderSubtle), 1f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x131620));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, UiTheme.S(22f, 14f));
        ImGui.BeginChild(
            "##Footer",
            new Vector2(io.DisplaySize.X - sidebarW - 1f, footerH),
            ImGuiChildFlags.AlwaysUseWindowPadding,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        DrawFooter();
        ImGui.EndChild();

        ImGui.End();

        if (_mode == AppMode.Exporting && _exporter != null)
            DrawExportModal();
    }

    private void DrawUpdateBanner()
    {
        var update = _availableUpdate;
        if (update == null || _updateDismissed) return;

        ImGui.PushStyleColor(ImGuiCol.Border, UiTheme.AccentCyan with { W = 0.65f });
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x162033));
        UiTheme.BeginAutoCard("##UpdateBanner", -1f, padding: 12f);

        if (!_downloadingUpdate)
        {
            float availW = ImGui.GetContentRegionAvail().X;
            float btnUpdateW = UiTheme.S(122f);
            float btnNotesW = UiTheme.S(112f);
            float btnDismissW = UiTheme.S(34f);
            float btnH = UiTheme.S(32f);
            float spacing = ImGui.GetStyle().ItemSpacing.X;
            float rightControlsW = btnUpdateW + btnNotesW + btnDismissW + spacing * 2f;

            ImGui.AlignTextToFramePadding();
            UiTheme.Text(UiTheme.AccentCyanHover, L10n.UpdateAvailable(update.VersionTag));

            float nextX = MathF.Floor(MathF.Max(ImGui.GetCursorPosX(), availW - rightControlsW + ImGui.GetStyle().WindowPadding.X));
            ImGui.SameLine();
            if (ImGui.GetCursorPosX() < nextX)
                ImGui.SetCursorPosX(nextX);

            if (UiTheme.PrimaryButton($"{L10n.BtnUpdateNow}##UpdateNow", new Vector2(btnUpdateW, btnH)))
                StartUpdateDownload(update);

            ImGui.SameLine();
            if (UiTheme.SecondaryButton($"{L10n.BtnWhatsNew}##WhatsNew", new Vector2(btnNotesW, btnH)))
            {
                if (AppUpdater.IsAllowedGitHubUrl(update.HtmlUrl))
                {
                    try { Process.Start(new ProcessStartInfo(update.HtmlUrl) { UseShellExecute = true }); }
                    catch (Exception ex) { _errorMessage = ex.Message; }
                }
            }

            ImGui.SameLine();
            if (UiTheme.Button("×##DismissUpdate", new Vector2(btnDismissW, btnH)))
                _updateDismissed = true;

            if (!string.IsNullOrEmpty(_updateError))
            {
                ImGui.Spacing();
                UiTheme.Text(UiTheme.AccentRed, _updateError);
            }
        }
        else
        {
            long dl = Interlocked.Read(ref _updateDownloadedBytes);
            long tot = Interlocked.Read(ref _updateTotalBytes);
            double dlMb = dl / (1024.0 * 1024.0);
            double totMb = tot / (1024.0 * 1024.0);
            float frac = tot > 0 ? Math.Clamp((float)((double)dl / tot), 0f, 1f) : 0f;
            string overlay = tot > 0
                ? L10n.UpdateDownloadingProgress(update.VersionTag, frac * 100.0, dlMb, totMb)
                : L10n.UpdateDownloadingIndeterminate(update.VersionTag, dlMb);

            float cancelW = UiTheme.S(96f);
            float barH = UiTheme.S(30f);
            float barW = MathF.Floor(MathF.Max(UiTheme.S(160f), ImGui.GetContentRegionAvail().X - cancelW - ImGui.GetStyle().ItemSpacing.X));
            ImGui.ProgressBar(frac, new Vector2(barW, barH), overlay);
            ImGui.SameLine();
            if (UiTheme.Button($"{L10n.BtnCancel}##CancelUpdate", new Vector2(cancelW, barH)))
                _updateCts?.Cancel();
        }

        UiTheme.EndCard();
        ImGui.PopStyleColor(2);
        ImGui.Spacing();
    }

    private void DrawSidebar(float sidebarW, float totalH)
    {
        // Brand Header with osu!-inspired circle emblem
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var center = new Vector2(p.X + UiTheme.S(16f), p.Y + UiTheme.S(16f));
        dl.AddCircleFilled(center, UiTheme.S(14f), UiTheme.Col32(UiTheme.AccentPink));
        dl.AddCircle(center, UiTheme.S(14f), UiTheme.Col32(Vector4.One), 32, MathF.Max(1.8f, UiTheme.S(2.2f)));
        dl.AddCircleFilled(center, UiTheme.S(5f), UiTheme.Col32(Vector4.One));

        ImGui.SetCursorPos(UiTheme.S(54f, 18f));
        if (_fonts != null) ImGui.PushFont(_fonts.Title);
        ImGui.TextColored(UiTheme.TextPrimary, "OsuRender");
        if (_fonts != null) ImGui.PopFont();

        ImGui.SetCursorPos(UiTheme.S(54f, 46f));
        ImGui.TextColored(UiTheme.TextMuted, "osu!standard · OpenGL");

        ImGui.SetCursorPosY(UiTheme.S(84f));
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UiTheme.TextMuted, L10n.NavHeader);
        ImGui.Spacing();

        if (UiTheme.NavItem($"{L10n.NavReplays}##NavReplays", _activeSection == NavSection.Replays))
            _activeSection = NavSection.Replays;
        if (UiTheme.NavItem($"{L10n.NavSkin}##NavSkin", _activeSection == NavSection.Skin))
            _activeSection = NavSection.Skin;
        if (UiTheme.NavItem($"{L10n.NavVideo}##NavVideo", _activeSection == NavSection.Video))
            _activeSection = NavSection.Video;
        if (UiTheme.NavItem($"{L10n.NavVisuals}##NavVisuals", _activeSection == NavSection.Visuals))
            _activeSection = NavSection.Visuals;

        // Bottom block inside sidebar: preset card + version/updates + EN/RU toggle
        float summaryH = UiTheme.S(182f);
        float bottomControlsH = UiTheme.S(84f);
        float bottomBlockH = summaryH + bottomControlsH;
        float bottomY = MathF.Floor(MathF.Max(ImGui.GetCursorPosY() + UiTheme.S(14f), totalH - bottomBlockH - UiTheme.S(16f)));
        ImGui.SetCursorPosY(bottomY);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.BgCard);
        UiTheme.BeginCard("##SidebarSummary", new Vector2(-1, summaryH), padding: 12f);
        UiTheme.Text(UiTheme.TextMuted, L10n.PresetHeader);
        ImGui.Spacing();
        UiTheme.Text(UiTheme.TextPrimary, $"{_settings.VideoWidth}×{_settings.VideoHeight} · {_settings.Fps} FPS");
        UiTheme.Text(UiTheme.AccentCyan, $"{L10n.CodecShort(_settings.Codec)} · CQ {_settings.Quality}");
        UiTheme.Text(UiTheme.TextSecondary, L10n.PresetBgAudio(_settings.BackgroundDim * 100f, _settings.MusicVolume * 100f, _settings.HitsoundVolume * 100f));
        ImGui.Spacing();
        if (UiTheme.Button($"{L10n.BtnSaveDefaultShort}##SidebarSaveDef", new Vector2(-1, UiTheme.S(32f))))
        {
            SaveAllAsDefaults();
        }
        UiTheme.EndCard();
        ImGui.PopStyleColor();

        ImGui.Spacing();

        // Version + Check updates row
        float availW = MathF.Floor(ImGui.GetContentRegionAvail().X);
        ImGui.AlignTextToFramePadding();
        UiTheme.Text(UiTheme.TextMuted, $"v{Program.CurrentVersion}");
        ImGui.SameLine();
        float checkW = MathF.Floor(MathF.Max(UiTheme.S(116f), availW - UiTheme.S(54f)));
        float curX = ImGui.GetCursorPosX();
        float targetX = MathF.Floor(ImGui.GetStyle().WindowPadding.X + availW - checkW);
        if (targetX > curX) ImGui.SetCursorPosX(targetX);

        ImGui.BeginDisabled(_checkingUpdates || _downloadingUpdate);
        string checkLabel = _checkingUpdates ? L10n.BtnCheckingUpdates : L10n.BtnCheckUpdates;
        if (UiTheme.Button($"{checkLabel}##CheckUpdates", new Vector2(checkW, UiTheme.S(30f))))
            StartUpdateCheck(manual: true);
        ImGui.EndDisabled();

        // Compact EN | RU toggle row
        float langGap = UiTheme.S(6f);
        float langBtnW = MathF.Floor((availW - langGap) * 0.5f);
        float langBtnRightW = MathF.Floor(availW - langGap - langBtnW);
        bool isRu = L10n.IsRussian;
        if (UiTheme.ChipButton("EN##LangEn", !isRu, width: langBtnW / UiTheme.Scale, height: 30f))
            SwitchLanguage("en");
        ImGui.SameLine(0f, langGap);
        if (UiTheme.ChipButton("RU##LangRu", isRu, width: langBtnRightW / UiTheme.Scale, height: 30f))
            SwitchLanguage("ru");
    }

    private bool CanPrepare => _selectedReplay != null && _selectedBeatmapExists && !_selectionLoading &&
        !_findingHighlight && _mode == AppMode.Launcher;

    private bool ValidTrim => !_trimEnabled || (double.IsFinite(_trimStartSec) && double.IsFinite(_trimEndSec)
        && (_trimEndSec == 0 || _trimEndSec > _trimStartSec));

    private string ClipDescription()
    {
        if (_montage.Length > 0)
        {
            var cuts = ShortsFinder.Merge(_montage);
            return $"Shorts   {cuts.Length}   /   {ClipTimeline.FormatTime(cuts.Sum(c => c.Duration))}";
        }
        string end = _trimEndSec > 0 ? ClipTimeline.FormatTime(_trimEndSec) : L10n.ClipToEnd;
        return $"{L10n.ClipRange}   {ClipTimeline.FormatTime(_trimStartSec)}  -  {end}";
    }

    private void DrawFooter()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        float prevBtnW = UiTheme.S(142f);
        float queueBtnW = UiTheme.S(102f);
        float renderBtnW = UiTheme.S(158f);
        float btnH = UiTheme.S(42f);
        float rightBtnsW = prevBtnW + queueBtnW + renderBtnW + UiTheme.S(20f);

        // Left status / error text
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.BeginChild(
            "##FooterStatus",
            new Vector2(MathF.Max(UiTheme.S(100f), availW - rightBtnsW - UiTheme.S(16f)), UiTheme.S(46f)),
            ImGuiChildFlags.None,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        ImGui.SetCursorPosY(UiTheme.S(11f));
        if (_mode == AppMode.Preparing)
            ImGui.TextColored(UiTheme.AccentCyan, _prepareStatus);
        else if (!string.IsNullOrEmpty(_errorMessage))
            ImGui.TextColored(UiTheme.AccentRed, _errorMessage);
        else if (!ValidTrim)
            ImGui.TextColored(UiTheme.AccentRed, L10n.ClipInvalid);
        else if (_trimEnabled)
            ImGui.TextColored(UiTheme.AccentPink, ClipDescription());
        else
            ImGui.TextColored(UiTheme.TextSecondary, _statusMessage);
        ImGui.EndChild();

        ImGui.SameLine();
        ImGui.BeginDisabled(!CanPrepare);
        if (UiTheme.SecondaryButton($"{L10n.BtnPreview}##FooterPreview", new Vector2(prevBtnW, btnH)))
            StartSessionAsync(export: false);
        ImGui.SameLine();
        ImGui.BeginDisabled(!ValidTrim);
        if (UiTheme.Button($"{L10n.BtnAddToQueue}##FooterQueue", new Vector2(queueBtnW, btnH)))
            AddCurrentReplayToQueue();
        ImGui.SameLine();
        if (UiTheme.PrimaryButton($"{L10n.BtnRenderMp4}##FooterRender", new Vector2(renderBtnW, btnH)))
            StartSessionAsync(export: true);
        ImGui.EndDisabled();
        ImGui.EndDisabled();
    }

    private void DrawReplaySection()
    {
        // Top card: osu! path + file pickers + drag&drop hint (auto-resized, never scrolls)
        UiTheme.BeginAutoCard("##SourceCard", -1f, padding: 14f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelOsuFolder);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Max(UiTheme.S(220f), ImGui.GetContentRegionAvail().X - UiTheme.S(212f)));
        ImGui.InputText("##OsuPath", ref _osuPathInput, 512);
        ImGui.SameLine();
        if (ImGui.Button($"{L10n.BtnBrowse}##BrowseOsu", new Vector2(UiTheme.S(92f), 0)))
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
        if (ImGui.Button($"{L10n.BtnRefresh}##RefreshLib", new Vector2(UiTheme.S(96f), 0)))
        {
            _settings.OsuPath = _osuPathInput;
            _settings.Save();
            ReloadLibraryAsync(_osuPathInput);
        }

        ImGui.Spacing();
        if (ImGui.Button($"{L10n.BtnOpenOsr}##OpenOsr"))
        {
            using var dlg = new OpenFileDialog { Filter = L10n.DialogFilterOsr };
            if (dlg.ShowDialog() == DialogResult.OK)
                HandleOpenedFile(dlg.FileName);
        }
        ImGui.SameLine();
        if (ImGui.Button($"{L10n.BtnOpenOszOsu}##OpenBeatmap"))
        {
            using var dlg = new OpenFileDialog { Filter = L10n.DialogFilterBeatmap };
            if (dlg.ShowDialog() == DialogResult.OK)
                HandleOpenedFile(dlg.FileName);
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextMuted, $"   {L10n.DragDropHint}");
        UiTheme.EndCard();

        ImGui.Spacing();

        // Two-column area: Left replay list, Right detail card with beatmap cover
        float remainH = MathF.Floor(MathF.Max(UiTheme.S(240f), ImGui.GetContentRegionAvail().Y));
        float leftW = MathF.Floor(ImGui.GetContentRegionAvail().X * 0.58f);

        // Left: Search + Sort + Autosaved toggle + Virtualized Replay List card
        UiTheme.BeginCard("##ReplayListCard", new Vector2(leftW, remainH), padding: 14f);
        float sortComboW = UiTheme.S(152f);
        float filterW = MathF.Max(UiTheme.S(120f), ImGui.GetContentRegionAvail().X - sortComboW - ImGui.GetStyle().ItemSpacing.X);
        ImGui.SetNextItemWidth(filterW);
        ImGui.InputTextWithHint("##Filter", L10n.SearchReplaysHint, ref _replayFilter, 128);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(sortComboW);
        string sortPreview = GetSortLabel(_replaySort);
        if (ImGui.BeginCombo("##SortCombo", sortPreview))
        {
            foreach (ReplaySortMode mode in Enum.GetValues<ReplaySortMode>())
            {
                bool sel = mode == _replaySort;
                if (ImGui.Selectable(GetSortLabel(mode), sel))
                    _replaySort = mode;
            }
            ImGui.EndCombo();
        }

        bool scanAutosaved = _settings.ScanAutosavedReplays;
        if (ImGui.Checkbox($"{L10n.ChkScanAutosaved}##ScanAuto", ref scanAutosaved))
        {
            _settings.ScanAutosavedReplays = scanAutosaved;
            _settings.Save();
            if (!string.IsNullOrEmpty(_settings.OsuPath))
                ReloadLibraryAsync(_settings.OsuPath);
        }

        EnsureFilteredReplayIndices();

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.BeginChild("##ReplayScroll", new Vector2(-1, -1), ImGuiChildFlags.None);
        if (_libraryLoading)
        {
            ImGui.TextColored(UiTheme.TextSecondary, L10n.LoadingReplays);
        }
        else if (_filteredReplayIndices.Count == 0)
        {
            ImGui.TextColored(UiTheme.TextMuted, L10n.NoReplaysFound);
        }
        else
        {
            var dl = ImGui.GetWindowDrawList();
            float rowH = UiTheme.S(50f);
            float rowRounding = UiTheme.S(7f);
            float selBarW = MathF.Max(3f, UiTheme.S(3.5f));
            float selBarInset = UiTheme.S(7f);

            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0f, UiTheme.S(3f)));
            unsafe
            {
                ImGuiListClipper* rawClipper = ImGuiNative.ImGuiListClipper_ImGuiListClipper();
                var clipper = new ImGuiListClipperPtr(rawClipper);
                clipper.Begin(_filteredReplayIndices.Count, -1f);
                while (clipper.Step())
                {
                    for (int row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                    {
                        int libIdx = _filteredReplayIndices[row];
                        var r = _library.Replays[libIdx];
                        bool selected = libIdx == _selectedReplayIndex;
                        var rowPos = ImGui.GetCursorScreenPos();
                        float rowW = ImGui.GetContentRegionAvail().X;

                        ImGui.PushID(libIdx);
                        bool clicked = ImGui.InvisibleButton("##Row", new Vector2(rowW, rowH));
                        bool hovered = ImGui.IsItemHovered();
                        ImGui.PopID();

                        if (clicked) SelectReplayFromLibrary(libIdx);

                        var rowBg = selected ? UiTheme.AccentPink with { W = 0.16f }
                            : hovered ? UiTheme.BgCardHover
                            : UiTheme.Hex(0x161A25, 0.75f);
                        dl.AddRectFilled(rowPos, rowPos + new Vector2(rowW, rowH), UiTheme.Col32(rowBg), rowRounding);

                        if (selected)
                        {
                            dl.AddRectFilled(
                                rowPos + new Vector2(0, selBarInset),
                                rowPos + new Vector2(selBarW, rowH - selBarInset),
                                UiTheme.Col32(UiTheme.AccentPink),
                                UiTheme.S(2f));
                        }

                        string modsStr = r.Mods.ToShortString();
                        string accStr = string.Create(CultureInfo.InvariantCulture, $"{r.Accuracy:0.00}%");
                        var accSz = ImGui.CalcTextSize(accStr);
                        var modSz = ImGui.CalcTextSize(modsStr);
                        float badgeW = modSz.X + UiTheme.S(14f);

                        float rightX = MathF.Floor(rowPos.X + rowW - UiTheme.S(10f));
                        dl.AddText(new Vector2(MathF.Floor(rightX - accSz.X), MathF.Floor(rowPos.Y + UiTheme.S(6f))), UiTheme.Col32(UiTheme.TextPrimary), accStr);

                        Vector4 modCol = modsStr == "NM" ? UiTheme.TextMuted : UiTheme.AccentCyan;
                        float modPillH = MathF.Ceiling(modSz.Y) + UiTheme.S(2f);
                        var modRectMin = new Vector2(MathF.Floor(rightX - badgeW), MathF.Floor(rowPos.Y + rowH - modPillH - UiTheme.S(5f)));
                        var modRectMax = new Vector2(rightX, modRectMin.Y + modPillH);
                        dl.AddRectFilled(modRectMin, modRectMax, UiTheme.Col32(modCol with { W = 0.18f }), UiTheme.S(4f));
                        dl.AddText(new Vector2(MathF.Floor(modRectMin.X + UiTheme.S(7f)), MathF.Floor(modRectMin.Y + UiTheme.S(1f))), UiTheme.Col32(modCol), modsStr);

                        float rightBlockW = MathF.Max(accSz.X, badgeW);
                        if (r.StarRating > 0.0)
                        {
                            string srStr = string.Create(CultureInfo.InvariantCulture, $"{r.StarRating:0.00}");
                            var srSz = ImGui.CalcTextSize(srStr);
                            float starR = UiTheme.S(4.5f);
                            float srPillW = MathF.Ceiling(srSz.X) + starR * 2f + UiTheme.S(14f);
                            float srRight = modRectMin.X - UiTheme.S(6f);
                            var srMin = new Vector2(MathF.Floor(srRight - srPillW), modRectMin.Y);
                            var srMax = new Vector2(srRight, modRectMax.Y);
                            var srCol = UiTheme.StarRatingColor(r.StarRating);
                            dl.AddRectFilled(srMin, srMax, UiTheme.Col32(srCol with { W = 0.16f }), UiTheme.S(4f));
                            UiTheme.DrawStarIcon(dl, new Vector2(srMin.X + UiTheme.S(6f) + starR, MathF.Floor((srMin.Y + srMax.Y) * 0.5f)), starR, UiTheme.Col32(srCol));
                            dl.AddText(new Vector2(MathF.Floor(srMin.X + UiTheme.S(6f) + starR * 2f + UiTheme.S(4f)), MathF.Floor(srMin.Y + UiTheme.S(1f))), UiTheme.Col32(srCol), srStr);
                            rightBlockW = MathF.Max(rightBlockW, badgeW + UiTheme.S(6f) + srPillW);
                        }

                        float maxTextX = MathF.Floor(rightX - rightBlockW - UiTheme.S(14f));
                        dl.PushClipRect(rowPos + new Vector2(UiTheme.S(12f), 0), new Vector2(maxTextX, rowPos.Y + rowH), true);
                        dl.AddText(new Vector2(MathF.Floor(rowPos.X + UiTheme.S(12f)), MathF.Floor(rowPos.Y + UiTheme.S(6f))), UiTheme.Col32(UiTheme.TextPrimary), r.BeatmapTitle);
                        dl.AddText(new Vector2(MathF.Floor(rowPos.X + UiTheme.S(12f)), MathF.Floor(rowPos.Y + UiTheme.S(27f))), UiTheme.Col32(UiTheme.TextSecondary), $"{r.PlayerName}  ·  {r.MaxCombo}x  ·  {r.Timestamp.ToLocalTime():dd.MM.yyyy}");
                        dl.PopClipRect();
                    }
                }
                clipper.End();
                ImGuiNative.ImGuiListClipper_destroy(rawClipper);
            }
            ImGui.PopStyleVar();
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
            ImGui.SetCursorPos(UiTheme.S(18f, 18f));
            ImGui.PushTextWrapPos(ImGui.GetContentRegionAvail().X - UiTheme.S(18f));
            ImGui.TextColored(UiTheme.TextMuted, L10n.SelectReplayPrompt);
            ImGui.PopTextWrapPos();
            return;
        }

        var dl = ImGui.GetWindowDrawList();
        var cardMin = ImGui.GetCursorScreenPos();
        float cardW = ImGui.GetContentRegionAvail().X;
        float bannerH = UiTheme.S(152f);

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
            dl.AddImageRounded((nint)_cardBgTexture.Handle, cardMin, bannerMax, uv0, uv1, UiTheme.Col32(Vector4.One), UiTheme.S(10f), ImDrawFlags.RoundCornersTop);
        }
        else
        {
            dl.AddRectFilledMultiColor(cardMin, bannerMax,
                UiTheme.Col32(UiTheme.Hex(0x23293E)), UiTheme.Col32(UiTheme.Hex(0x2D1E34)),
                UiTheme.Col32(UiTheme.Hex(0x1B1F2C)), UiTheme.Col32(UiTheme.Hex(0x1B1F2C)));
        }

        // Smooth dark gradient over bottom of banner for crisp text legibility
        dl.AddRectFilledMultiColor(
            cardMin + new Vector2(0, UiTheme.S(20f)), bannerMax,
            UiTheme.Col32(new Vector4(0.06f, 0.07f, 0.10f, 0.25f)),
            UiTheme.Col32(new Vector4(0.06f, 0.07f, 0.10f, 0.25f)),
            UiTheme.Col32(UiTheme.BgCard with { W = 0.98f }),
            UiTheme.Col32(UiTheme.BgCard with { W = 0.98f }));

        // Player, Mods & Star Rating pills in top-left of banner
        ImGui.SetCursorPos(UiTheme.S(14f, 12f));
        UiTheme.DrawBadge(_selectedReplay.PlayerName, UiTheme.Hex(0x0F1117, 0.80f), UiTheme.TextPrimary);
        ImGui.SameLine();
        string mods = _selectedReplay.Mods.ToShortString();
        UiTheme.DrawBadge(mods, mods == "NM" ? UiTheme.Hex(0x0F1117, 0.72f) : UiTheme.AccentPink with { W = 0.85f }, Vector4.One);
        if (_selectedReplayStars > 0.0)
        {
            ImGui.SameLine();
            UiTheme.DrawStarBadge(_selectedReplayStars);
        }

        // Map title anchored cleanly near bottom of banner
        if (_fonts != null) ImGui.PushFont(_fonts.Heading);
        var titleSz = ImGui.CalcTextSize(_selectedReplayTitle, false, MathF.Max(UiTheme.S(80f), cardW - UiTheme.S(32f)));
        float titleY = MathF.Max(UiTheme.S(46f), bannerH - MathF.Min(titleSz.Y, UiTheme.S(52f)) - UiTheme.S(12f));
        ImGui.SetCursorPos(new Vector2(UiTheme.S(16f), titleY));
        ImGui.PushTextWrapPos(cardW - UiTheme.S(16f));
        ImGui.TextColored(UiTheme.TextPrimary, _selectedReplayTitle);
        ImGui.PopTextWrapPos();
        if (_fonts != null) ImGui.PopFont();

        // 2. Card Body Stats
        ImGui.SetCursorPos(new Vector2(UiTheme.S(16f), bannerH + UiTheme.S(12f)));
        ImGui.BeginGroup();

        // Accuracy & Combo highlight row
        float statW = MathF.Floor((cardW - UiTheme.S(44f)) * 0.5f);
        DrawStatTile("##AccTile", L10n.StatAccuracy, string.Create(CultureInfo.InvariantCulture, $"{_selectedReplay.Accuracy:0.00}%"), UiTheme.AccentCyan, statW);
        ImGui.SameLine();
        DrawStatTile("##ComboTile", L10n.StatMaxCombo, $"{_selectedReplay.MaxCombo}x", UiTheme.AccentPink, statW);

        ImGui.Spacing();

        // 300 / 100 / 50 / Miss grid
        float qW = MathF.Floor((cardW - UiTheme.S(62f)) * 0.25f);
        DrawMiniCountTile("##C300", "300", _selectedReplay.Count300, UiTheme.AccentCyan, qW);
        ImGui.SameLine();
        DrawMiniCountTile("##C100", "100", _selectedReplay.Count100, UiTheme.AccentGreen, qW);
        ImGui.SameLine();
        DrawMiniCountTile("##C50", "50", _selectedReplay.Count50, UiTheme.AccentOrange, qW);
        ImGui.SameLine();
        DrawMiniCountTile("##CMiss", L10n.TileMissLabel, _selectedReplay.CountMiss, UiTheme.AccentRed, qW);

        ImGui.Spacing();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelScore(_selectedReplay.TotalScore));
        ImGui.SameLine(MathF.Max(UiTheme.S(160f), cardW * 0.54f));
        string ppText = _selectedReplayPp > 0.5 ? L10n.LabelPp(_selectedReplayPp) : L10n.LabelPpPending;
        ImGui.TextColored(UiTheme.AccentCyan, ppText);
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelDate(_selectedReplay.Timestamp.ToLocalTime()));
        if (_selectedReplayDurationSec > 0.5)
        {
            int durTotal = Math.Max(0, (int)Math.Round(_selectedReplayDurationSec));
            string durStr = $"{durTotal / 60}:{durTotal % 60:D2}";
            ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelDuration(durStr));
        }
        else if (_selectedBeatmapExists)
        {
            ImGui.TextColored(UiTheme.TextMuted, L10n.LabelDurationPending);
        }
        ImGui.Spacing();

        bool hasMap = _selectedBeatmapExists;
        if (hasMap)
            UiTheme.DrawBadge(L10n.BadgeMapFound, UiTheme.AccentGreen with { W = 0.16f }, UiTheme.AccentGreen);
        else
            UiTheme.DrawBadge(L10n.BadgeMapMissing, UiTheme.AccentRed with { W = 0.18f }, UiTheme.AccentRed);

        ImGui.EndGroup();
    }

    private void DrawStatTile(string id, string label, string value, Vector4 accent, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x151822));
        UiTheme.BeginCard(id, new Vector2(width, UiTheme.S(70f)), padding: 11f);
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
        UiTheme.BeginCard(id, new Vector2(width, UiTheme.S(60f)), padding: 9f);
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
        SetStatus(L10n.StatusSavedAllDefaults);
    }

    private void DrawSkinSection()
    {
        UiTheme.SectionTitle(L10n.SkinTitle, _fonts);

        UiTheme.BeginAutoCard("##SkinPickerCard", -1f, padding: 18f);
        UiTheme.Text(UiTheme.TextSecondary, L10n.SkinInstalledLabel);
        ImGui.Spacing();
        ImGui.SetNextItemWidth(UiTheme.S(460f));
        string previewSkin = string.IsNullOrEmpty(_settings.SelectedSkin) ? L10n.SkinNoneSelected : _settings.SelectedSkin;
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
            UiTheme.DrawBadge(L10n.BadgeDefaultSkin, UiTheme.AccentGreen with { W = 0.16f }, UiTheme.AccentGreen);
        }
        else if (!string.IsNullOrEmpty(_settings.SelectedSkin))
        {
            if (UiTheme.SecondaryButton($"{L10n.BtnSetDefaultSkin}##SetDefaultSkin", UiTheme.S(236f, 32f)))
            {
                _settings.SetDefaultSkin(_settings.SelectedSkin);
                RefreshUserDefaultsCache();
                SetStatus(L10n.StatusDefaultSkinSaved(_settings.SelectedSkin));
            }
        }

        ImGui.Spacing();
        UiTheme.Text(UiTheme.TextMuted, L10n.SkinsFoundNote(_library.Skins.Count));
        if (!string.IsNullOrEmpty(_userDefaultSkin))
            UiTheme.Text(UiTheme.TextSecondary, L10n.SavedDefaultSkin(_userDefaultSkin));
        UiTheme.EndCard();

        ImGui.Spacing();

        UiTheme.BeginAutoCard("##SkinOptionsCard", -1f, padding: 18f);
        ImGui.TextColored(UiTheme.TextSecondary, L10n.SkinBeatmapResources);
        ImGui.Spacing();
        bool useMapSkin = _settings.UseBeatmapSkin;
        if (ImGui.Checkbox($"{L10n.ChkUseBeatmapSkin}##UseMapSkin", ref useMapSkin))
        {
            _settings.UseBeatmapSkin = useMapSkin;
            _settings.Save();
        }
        bool useMapHs = _settings.UseBeatmapHitsounds;
        if (ImGui.Checkbox($"{L10n.ChkUseBeatmapHitsounds}##UseMapHs", ref useMapHs))
        {
            _settings.UseBeatmapHitsounds = useMapHs;
            _settings.Save();
        }
        UiTheme.EndCard();
    }

    private static string GetSortLabel(ReplaySortMode mode) => mode switch
    {
        ReplaySortMode.AccuracyDesc => L10n.SortAccuracy,
        ReplaySortMode.StarsDesc => L10n.SortStars,
        ReplaySortMode.TitleAsc => L10n.SortTitle,
        _ => L10n.SortDate
    };

    private void EnsureFilteredReplayIndices()
    {
        if (_builtReplayRevision == _libraryRevision &&
            string.Equals(_cachedReplayFilter, _replayFilter, StringComparison.Ordinal) &&
            _cachedReplaySort == _replaySort)
        {
            return;
        }

        _builtReplayRevision = _libraryRevision;
        _cachedReplayFilter = _replayFilter;
        _cachedReplaySort = _replaySort;
        _filteredReplayIndices.Clear();

        var replays = _library.Replays;
        for (int i = 0; i < replays.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(_replayFilter))
            {
                var r = replays[i];
                bool match = r.BeatmapTitle.Contains(_replayFilter, StringComparison.OrdinalIgnoreCase) ||
                             r.PlayerName.Contains(_replayFilter, StringComparison.OrdinalIgnoreCase) ||
                             r.Mods.ToShortString().Contains(_replayFilter, StringComparison.OrdinalIgnoreCase);
                if (!match) continue;
            }
            _filteredReplayIndices.Add(i);
        }

        switch (_replaySort)
        {
            case ReplaySortMode.AccuracyDesc:
                _filteredReplayIndices.Sort((a, b) => replays[b].Accuracy.CompareTo(replays[a].Accuracy));
                break;
            case ReplaySortMode.StarsDesc:
                _filteredReplayIndices.Sort((a, b) => replays[b].StarRating.CompareTo(replays[a].StarRating));
                break;
            case ReplaySortMode.TitleAsc:
                _filteredReplayIndices.Sort((a, b) => string.Compare(replays[a].BeatmapTitle, replays[b].BeatmapTitle, StringComparison.OrdinalIgnoreCase));
                break;
            default:
                _filteredReplayIndices.Sort((a, b) => replays[b].Timestamp.CompareTo(replays[a].Timestamp));
                break;
        }
    }

    private void DrawVideoSection()
    {
        UiTheme.SectionTitle(L10n.VideoTitle, _fonts);

        // Card 1: Quick Presets, Resolution & FPS chips
        UiTheme.BeginAutoCard("##ResFpsCard", -1f, padding: 14f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, UiTheme.S(8f, 5f));

        float padX = ImGui.GetStyle().WindowPadding.X;
        float spacingX = ImGui.GetStyle().ItemSpacing.X;
        float maxLabelW = MathF.Max(
            ImGui.CalcTextSize(L10n.LabelPresets).X,
            MathF.Max(ImGui.CalcTextSize(L10n.LabelResolution).X, ImGui.CalcTextSize(L10n.LabelFps).X));
        float chipStartX = MathF.Max(UiTheme.S(120f), padX + maxLabelW + spacingX + UiTheme.S(4f));

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelPresets);
        ImGui.SameLine(chipStartX);
        (string Name, int W, int H, int Fps)[] quickPresets =
        {
            ("1080p 60", 1920, 1080, 60),
            ("1080p 120", 1920, 1080, 120),
            ("1440p 60", 2560, 1440, 60),
            ("Shorts 9:16", 1080, 1920, 60)
        };
        for (int i = 0; i < quickPresets.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            var p = quickPresets[i];
            bool active = _settings.VideoWidth == p.W && _settings.VideoHeight == p.H && _settings.Fps == p.Fps;
            if (UiTheme.ChipButton($"{p.Name}##QP_{i}", active, 118f, 28f))
            {
                _settings.VideoWidth = p.W;
                _settings.VideoHeight = p.H;
                _settings.Fps = p.Fps;
                SyncPresetIndicesFromSettings();
                _settings.Save();
            }
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelResolution);
        ImGui.SameLine(chipStartX);
        for (int i = 0; i <= FixedResPresets.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            string label = i < FixedResPresets.Length ? FixedResPresets[i].Label : $"{L10n.ResCustom}##ResCustom";
            if (UiTheme.ChipButton(label, _resPresetIndex == i, 94f, 28f))
            {
                _resPresetIndex = i;
                if (i < FixedResPresets.Length)
                {
                    _settings.VideoWidth = FixedResPresets[i].W;
                    _settings.VideoHeight = FixedResPresets[i].H;
                    _settings.Save();
                }
            }
        }
        if (_resPresetIndex == FixedResPresets.Length)
        {
            int w = _settings.VideoWidth, h = _settings.VideoHeight;
            ImGui.Dummy(new Vector2(MathF.Max(0f, chipStartX - padX - spacingX), 0));
            ImGui.SameLine(chipStartX);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiTheme.TextSecondary, $"{L10n.LabelWidth}:");
            ImGui.SameLine(0f, UiTheme.S(6f));
            ImGui.SetNextItemWidth(UiTheme.S(82f));
            if (ImGui.InputInt("##ResW", ref w, 0, 0)) _settings.VideoWidth = Math.Clamp(w, 320, 7680) & ~1;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
            ImGui.SameLine(0f, UiTheme.S(12f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiTheme.TextSecondary, "×");
            ImGui.SameLine(0f, UiTheme.S(12f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiTheme.TextSecondary, $"{L10n.LabelHeight}:");
            ImGui.SameLine(0f, UiTheme.S(6f));
            ImGui.SetNextItemWidth(UiTheme.S(82f));
            if (ImGui.InputInt("##ResH", ref h, 0, 0)) _settings.VideoHeight = Math.Clamp(h, 240, 4320) & ~1;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelFps);
        ImGui.SameLine(chipStartX);
        for (int i = 0; i < FpsPresets.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            int f = FpsPresets[i];
            if (UiTheme.ChipButton($"{f} FPS", _settings.Fps == f, 94f, 28f))
            {
                _settings.Fps = f;
                _settings.Save();
            }
        }
        ImGui.PopStyleVar();
        UiTheme.EndCard();

        ImGui.Spacing();

        // Middle 2-column row: Left = Codec & Motion Blur, Right = Batch Queue
        float colGap = UiTheme.S(12f);
        float leftCardW = MathF.Floor((ImGui.GetContentRegionAvail().X - colGap) * 0.52f);
        float midCardH = UiTheme.S(268f);

        UiTheme.BeginCard("##CodecCard", new Vector2(leftCardW, midCardH), padding: 14f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, UiTheme.S(8f, 6f));
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelCodecQuality);

        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##CodecCombo", L10n.CodecShort(_settings.Codec)))
        {
            foreach (VideoCodecType cType in Enum.GetValues<VideoCodecType>())
            {
                bool sel = _settings.Codec == cType;
                if (ImGui.Selectable($"{L10n.CodecShort(cType)}##CodecOpt_{cType}", sel))
                {
                    _settings.Codec = cType;
                    _settings.Save();
                }
            }
            ImGui.EndCombo();
        }

        bool fade = _settings.FadeEdges;
        if (ImGui.Checkbox(L10n.IsRussian ? "Затухание видео и звука · 3 с" : "Fade video and audio · 3 s", ref fade))
        {
            _settings.FadeEdges = fade;
            _settings.Save();
        }
        ImGui.BeginDisabled(_settings.Codec is not (VideoCodecType.AutoNvenc or VideoCodecType.H264Nvenc or VideoCodecType.HevcNvenc or VideoCodecType.Av1Nvenc));
        int preset = _settings.NvencPreset;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##NVENC", ref preset, 1, 7, "NVENC   P%d")) _settings.NvencPreset = preset;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L10n.IsRussian ? "P1 быстрее · P7 выше качество" : "P1 faster · P7 higher quality");
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
        ImGui.EndDisabled();

        int cq = _settings.Quality;
        ImGui.TextColored(UiTheme.TextSecondary, $"{L10n.SliderQuality}: {cq}");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##Quality", ref cq, 12, 32, ""))
            _settings.Quality = cq;
        if (ImGui.IsItemDeactivatedAfterEdit())
            _settings.Save();

        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelMotionBlur);
        int[] blurOptions = { 1, 2, 4, 8 };
        float blurAvail = ImGui.GetContentRegionAvail().X;
        float blurW = MathF.Floor((blurAvail - UiTheme.S(24f)) / (4f * UiTheme.Scale));
        for (int i = 0; i < blurOptions.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            int b = blurOptions[i];
            string bLabel = b == 1 ? $"{L10n.MotionBlurOff}##MB_{b}" : $"{b}x##MB_{b}";
            if (UiTheme.ChipButton(bLabel, _settings.MotionBlurSamples == b, blurW, 28f))
            {
                _settings.MotionBlurSamples = b;
                _settings.Save();
            }
        }
        ImGui.PopStyleVar();
        UiTheme.EndCard();

        ImGui.SameLine();

        // Right card: Batch Render Queue
        UiTheme.BeginCard("##QueueCard", new Vector2(0, midCardH), padding: 14f);
        float qRightBtnsW = UiTheme.S(200f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.QueueTitle(_renderQueue.Count));
        ImGui.SameLine(MathF.Max(UiTheme.S(120f), ImGui.GetWindowWidth() - qRightBtnsW - UiTheme.S(14f)));

        ImGui.BeginDisabled(!CanPrepare || !ValidTrim);
        if (UiTheme.SecondaryButton($"{L10n.BtnAddToQueue}##AddQ", UiTheme.S(106f, 26f)))
            AddCurrentReplayToQueue();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(_renderQueue.Count == 0 || _mode != AppMode.Launcher);
        if (UiTheme.Button($"{L10n.BtnClearQueue}##ClrQ", UiTheme.S(86f, 26f)))
            _renderQueue.Clear();
        ImGui.EndDisabled();

        float listH = MathF.Max(UiTheme.S(60f), midCardH - UiTheme.S(102f));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Hex(0x131620));
        ImGui.BeginChild("##QueueList", new Vector2(-1, listH), ImGuiChildFlags.Border);
        if (_renderQueue.Count == 0)
        {
            ImGui.TextWrapped(L10n.QueueEmpty);
        }
        else
        {
            int removeIdx = -1;
            for (int i = 0; i < _renderQueue.Count; i++)
            {
                var item = _renderQueue[i];
                ImGui.PushID(i);
                float rmW = UiTheme.S(26f);
                ImGui.AlignTextToFramePadding();
                float txtW = MathF.Max(UiTheme.S(60f), ImGui.GetContentRegionAvail().X - rmW - UiTheme.S(8f));
                ImGui.TextUnformatted($"{i + 1}. {item.DisplayLabel}");
                ImGui.SameLine(MathF.Max(UiTheme.S(80f), ImGui.GetWindowWidth() - rmW - UiTheme.S(10f)));
                if (ImGui.SmallButton("×##RmQ"))
                    removeIdx = i;
                ImGui.PopID();
            }
            if (removeIdx >= 0)
                _renderQueue.RemoveAt(removeIdx);
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.BeginDisabled(_renderQueue.Count == 0 || _mode != AppMode.Launcher);
        if (UiTheme.PrimaryButton($"{L10n.BtnRenderQueue(_renderQueue.Count)}##RunQ", new Vector2(-1, UiTheme.S(30f))))
            StartBatchQueue();
        ImGui.EndDisabled();
        UiTheme.EndCard();

        ImGui.Spacing();

        // Bottom Card: Output folder, file, trim & recent exports
        UiTheme.BeginAutoCard("##OutputCard", -1f, padding: 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, UiTheme.S(8f, 5f));
        string outDir = _settings.OutputFolder;
        float outLabelW = UiTheme.S(68f);
        float chooseW = UiTheme.S(94f);
        float openDirW = UiTheme.S(122f);
        float outInputW = MathF.Max(UiTheme.S(200f), ImGui.GetContentRegionAvail().X - outLabelW - chooseW - openDirW - UiTheme.S(24f));

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelOutputFolder);
        ImGui.SameLine(UiTheme.S(14f) + outLabelW);
        ImGui.SetNextItemWidth(outInputW);
        if (ImGui.InputText("##OutDir", ref outDir, 512))
            _settings.OutputFolder = outDir;
        if (ImGui.IsItemDeactivatedAfterEdit())
            _settings.Save();
        ImGui.SameLine();
        if (UiTheme.SecondaryButton($"{L10n.BtnChooseFolder}##ChooseOutDir", new Vector2(chooseW, UiTheme.S(28f))))
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _settings.OutputFolder };
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                _settings.OutputFolder = dlg.SelectedPath;
                _settings.Save();
            }
        }
        ImGui.SameLine();
        if (UiTheme.SecondaryButton($"{L10n.BtnOpenOutputFolder}##OpenOutDir", new Vector2(openDirW, UiTheme.S(28f))))
        {
            try
            {
                string targetDir = string.IsNullOrWhiteSpace(_settings.OutputFolder)
                    ? AppSettings.GetDefaultOutputFolder()
                    : _settings.OutputFolder;
                Directory.CreateDirectory(targetDir);
                Process.Start(new ProcessStartInfo(targetDir) { UseShellExecute = true });
            }
            catch (Exception ex) { _errorMessage = ex.Message; }
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelOutputFile);
        ImGui.SameLine(UiTheme.S(14f) + outLabelW);
        ImGui.SetNextItemWidth(MathF.Max(UiTheme.S(260f), ImGui.GetContentRegionAvail().X));
        ImGui.InputText("##OutFile", ref _outputFileName, 256);

        ImGui.BeginDisabled(_mode != AppMode.Launcher || _findingHighlight);
        float trimBoxW = UiTheme.S(102f);
        if (ImGui.Checkbox($"{L10n.LabelTrim}##TrimChk", ref _trimEnabled)) _montage = [];
        ImGui.BeginDisabled(!_trimEnabled || _montage.Length > 0);
        ImGui.SameLine(0f, UiTheme.S(14f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelTrimFrom);
        ImGui.SameLine(0f, UiTheme.S(6f));
        ImGui.SetNextItemWidth(trimBoxW);
        if (ImGui.InputDouble("##TrimStart", ref _trimStartSec, 0, 0, "%.3f"))
            _trimStartSec = Math.Max(0, _trimStartSec);
        ImGui.SameLine(0f, UiTheme.S(14f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelTrimTo);
        ImGui.SameLine(0f, UiTheme.S(6f));
        ImGui.SetNextItemWidth(trimBoxW);
        if (ImGui.InputDouble("##TrimEnd", ref _trimEndSec, 0, 0, "%.3f"))
            _trimEndSec = Math.Max(0, _trimEndSec);
        ImGui.EndDisabled();

        ImGui.BeginDisabled(!CanPrepare);
        float bestBtnW = MathF.Max(UiTheme.S(136f), ImGui.CalcTextSize(L10n.BtnBestMoment).X + UiTheme.S(28f));
        float editBtnW = UiTheme.S(112f);
        float buttonGroupW = bestBtnW + editBtnW + UiTheme.S(8f);
        if (ImGui.GetItemRectMax().X + buttonGroupW + UiTheme.S(16f) < ImGui.GetWindowPos().X + ImGui.GetWindowWidth())
            ImGui.SameLine(ImGui.GetWindowWidth() - buttonGroupW - UiTheme.S(14f));
        if (UiTheme.SecondaryButton($"{L10n.BtnBestMoment}##BestMoment", new Vector2(bestBtnW, UiTheme.S(28f))))
            FindBestMomentAsync();
        ImGui.SameLine();
        if (UiTheme.PrimaryButton(L10n.ClipEditor, new Vector2(editBtnW, UiTheme.S(28f))))
            StartSessionAsync(export: false);
        ImGui.EndDisabled();
        ImGui.EndDisabled();

        if (_settings.RecentExports.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelRecentExports);
            int shown = 0;
            for (int i = 0; i < _settings.RecentExports.Count && shown < 3; i++)
            {
                string path = _settings.RecentExports[i];
                if (!File.Exists(path)) continue;
                shown++;
                ImGui.PushID(i);
                float btnOpenW = UiTheme.S(84f);
                float btnDirW = UiTheme.S(76f);
                float textMaxW = MathF.Max(UiTheme.S(120f), ImGui.GetContentRegionAvail().X - btnOpenW - btnDirW - UiTheme.S(16f));
                string name = Path.GetFileName(path);
                if (name.Length > 58) name = name[..55] + "...";

                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(name);
                ImGui.SameLine(MathF.Max(UiTheme.S(140f), ImGui.GetWindowWidth() - btnOpenW - btnDirW - UiTheme.S(22f)));
                if (UiTheme.SecondaryButton($"{L10n.BtnOpenShort}##RecOpen", new Vector2(btnOpenW, UiTheme.S(24f))))
                {
                    try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                    catch (Exception ex) { _errorMessage = ex.Message; }
                }
                ImGui.SameLine();
                if (UiTheme.Button($"{L10n.BtnFolderShort}##RecDir", new Vector2(btnDirW, UiTheme.S(24f))))
                {
                    try { Process.Start("explorer.exe", $"/select,\"{path}\""); }
                    catch (Exception ex) { _errorMessage = ex.Message; }
                }
                ImGui.PopID();
            }
        }

        ImGui.PopStyleVar();
        UiTheme.EndCard();
    }

    private void DrawVisualsSection()
    {
        UiTheme.SectionTitle(L10n.VisualsTitle, _fonts);

        float halfW = MathF.Floor((ImGui.GetContentRegionAvail().X - UiTheme.S(12f)) * 0.5f);
        float topCardH = UiTheme.S(306f);

        // Top-left card: Playfield visuals (non-scrolling)
        UiTheme.BeginCard("##PlayfieldCard", new Vector2(halfW, topCardH), padding: 14f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, UiTheme.S(8f, 6f));
        ImGui.TextColored(UiTheme.TextSecondary, L10n.CardPlayfield);

        float dim = _settings.BackgroundDim * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##Dim", ref dim, 0f, 100f, L10n.SliderBgDim)) _settings.BackgroundDim = dim / 100f;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

        float sliderOp = _settings.SliderBodyOpacity * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##SliderOpacity", ref sliderOp, 0f, 100f, L10n.SliderBodyOpacity)) _settings.SliderBodyOpacity = sliderOp / 100f;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

        float cSz = _settings.CursorSize;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##CursorSz", ref cSz, 0.5f, 2.0f, L10n.SliderCursorSize)) _settings.CursorSize = cSz;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

        float trail = _settings.CursorTrailLength;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##Trail", ref trail, 0f, 2.0f, L10n.SliderCursorTrail)) _settings.CursorTrailLength = trail;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextSecondary, L10n.LabelTrailStyle);
        ImGui.SameLine();
        float availTrail = ImGui.GetContentRegionAvail().X;
        float chipW = MathF.Floor((availTrail - UiTheme.S(8f)) * 0.5f);
        if (UiTheme.ChipButton($"{L10n.TrailOsuAuthentic}##TrailAuth", _settings.TrailStyle == CursorTrailStyle.OsuAuthentic, chipW, 28f))
        {
            _settings.TrailStyle = CursorTrailStyle.OsuAuthentic;
            _settings.Save();
        }
        ImGui.SameLine();
        if (UiTheme.ChipButton($"{L10n.TrailContinuous}##TrailCont", _settings.TrailStyle == CursorTrailStyle.SmoothContinuous, chipW, 28f))
        {
            _settings.TrailStyle = CursorTrailStyle.SmoothContinuous;
            _settings.Save();
        }

        bool snake = _settings.SnakingSliders;
        if (ImGui.Checkbox($"{L10n.ChkSnakingSliders}##Snake", ref snake)) { _settings.SnakingSliders = snake; _settings.Save(); }
        ImGui.SameLine(halfW * 0.50f);
        bool snakeOut = _settings.SnakingOutSliders;
        if (ImGui.Checkbox($"{L10n.ChkSnakingOutSliders}##SnakeOut", ref snakeOut)) { _settings.SnakingOutSliders = snakeOut; _settings.Save(); }
        ImGui.PopStyleVar();
        UiTheme.EndCard();

        ImGui.SameLine();

        // Top-right card: Audio volumes + Profile defaults + Startup update check (non-scrolling)
        UiTheme.BeginCard("##AudioCard", new Vector2(0, topCardH), padding: 14f);
        UiTheme.Text(UiTheme.TextSecondary, L10n.CardAudioProfile);
        ImGui.Spacing();

        float mus = _settings.MusicVolume * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##MusicVol", ref mus, 0f, 100f, L10n.SliderMusicVol)) _settings.MusicVolume = mus / 100f;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

        float hs = _settings.HitsoundVolume * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##HsVol", ref hs, 0f, 100f, L10n.SliderHitsoundVol)) _settings.HitsoundVolume = hs / 100f;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();

        ImGui.Spacing();
        float cardInnerW = MathF.Floor(ImGui.GetContentRegionAvail().X);
        float gap = ImGui.GetStyle().ItemSpacing.X;
        float saveBtnW = MathF.Floor(MathF.Min(UiTheme.S(236f), (cardInnerW - gap) * 0.60f));
        float loadBtnW = MathF.Floor(MathF.Max(UiTheme.S(110f), cardInnerW - saveBtnW - gap));

        if (UiTheme.SecondaryButton($"{L10n.BtnSaveAllDefaults}##SaveAllDef", new Vector2(saveBtnW, UiTheme.S(34f))))
        {
            SaveAllAsDefaults();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!_hasUserDefaults);
        if (UiTheme.Button($"{L10n.BtnLoadMyDefaults}##LoadMyDef", new Vector2(loadBtnW, UiTheme.S(34f))))
        {
            if (_settings.ApplyUserDefaults())
            {
                _settings.Save();
                L10n.SetLanguage(_settings.UiLanguage);
                SyncPresetIndicesFromSettings();
                _osuPathInput = _settings.OsuPath;
                SetStatus(L10n.StatusLoadedUserDefaults);
            }
        }
        ImGui.EndDisabled();

        ImGui.Spacing();
        if (UiTheme.Button($"{L10n.BtnFactoryDefaults}##FactoryDef", new Vector2(saveBtnW, UiTheme.S(32f))))
        {
            _settings.ResetToFactoryDefaults();
            _settings.Save();
            L10n.SetLanguage(_settings.UiLanguage);
            SyncPresetIndicesFromSettings();
            SetStatus(L10n.StatusResetFactoryDefaults);
        }

        ImGui.Spacing();
        CheckboxSetting($"{L10n.ChkCheckUpdatesStartup}##CheckUpdatesStartup", () => _settings.CheckUpdatesOnStartup, v => _settings.CheckUpdatesOnStartup = v);
        UiTheme.EndCard();

        ImGui.Spacing();

        // Bottom card: HUD toggles in 3 neat columns (auto-resized, never scrolls)
        UiTheme.BeginAutoCard("##HudCard", -1f, padding: 14f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, UiTheme.S(8f, 5f));
        ImGui.TextColored(UiTheme.TextSecondary, L10n.CardHud);

        CheckboxSetting($"{L10n.ChkShowHud}##ShowHud", () => _settings.ShowHud, v => _settings.ShowHud = v);
        ImGui.Separator();

        ImGui.BeginDisabled(!_settings.ShowHud);
        if (ImGui.BeginTable("##HudGrid", 3, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn();
            CheckboxSetting($"{L10n.ChkScore}##HudScore", () => _settings.ShowScore, v => _settings.ShowScore = v);
            CheckboxSetting($"{L10n.ChkCombo}##HudCombo", () => _settings.ShowCombo, v => _settings.ShowCombo = v);
            CheckboxSetting($"{L10n.ChkAccuracy}##HudAcc", () => _settings.ShowAccuracy, v => _settings.ShowAccuracy = v);
            CheckboxSetting($"{L10n.ChkHpBar}##HudHp", () => _settings.ShowHpBar, v => _settings.ShowHpBar = v);

            ImGui.TableNextColumn();
            CheckboxSetting($"{L10n.ChkHitError}##HudHitErr", () => _settings.ShowHitError, v => _settings.ShowHitError = v);
            CheckboxSetting($"{L10n.ChkKeyOverlay}##HudKeys", () => _settings.ShowKeyOverlay, v => _settings.ShowKeyOverlay = v);
            CheckboxSetting($"{L10n.ChkLivePp}##HudPp", () => _settings.ShowLivePp, v => _settings.ShowLivePp = v);
            CheckboxSetting($"{L10n.ChkStrainGraph}##HudStrain", () => _settings.ShowStrainGraph, v => _settings.ShowStrainGraph = v);

            ImGui.TableNextColumn();
            CheckboxSetting($"{L10n.ChkMods}##HudMods", () => _settings.ShowMods, v => _settings.ShowMods = v);
            CheckboxSetting($"{L10n.ChkPlayerName}##HudPlayer", () => _settings.ShowPlayerName, v => _settings.ShowPlayerName = v);
            CheckboxSetting($"{L10n.ChkProgressBar}##HudProg", () => _settings.ShowProgressBar, v => _settings.ShowProgressBar = v);
            CheckboxSetting($"{L10n.ChkHitCounters}##HudCounters", () => _settings.ShowHitCounters, v => _settings.ShowHitCounters = v);

            ImGui.EndTable();
        }
        ImGui.EndDisabled();
        ImGui.PopStyleVar();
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
        string modalId = $"{L10n.ExportModalTitle}##ExportModal";
        ImGui.OpenPopup(modalId);
        var center = ImGui.GetMainViewport().GetCenter();
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(UiTheme.S(520f, 232f), ImGuiCond.Appearing);
        bool open = true;
        if (ImGui.BeginPopupModal(modalId, ref open, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove))
        {
            var exp = _exporter!;
            if (!exp.IsCompleted && !exp.IsCancelled)
            {
                if (_isRenderingQueue)
                {
                    ImGui.TextColored(UiTheme.AccentPink, L10n.QueueItemProgress(_queueCurrentIndex, _queueTotalCount));
                }
                ImGui.TextColored(UiTheme.TextSecondary, L10n.ExportCodecLine(exp.CodecUsed, exp.Width, exp.Height, exp.Fps));
                ImGui.Spacing();
                ImGui.ProgressBar((float)exp.Progress, new Vector2(-1, UiTheme.S(26f)),
                    string.Create(CultureInfo.InvariantCulture, $"{exp.CurrentFrame} / {exp.TotalFrames}  ({exp.Progress * 100:0}%)"));
                ImGui.Spacing();
                ImGui.TextColored(UiTheme.AccentCyan, L10n.ExportSpeedEta(exp.RenderFps, TimeSpan.FromSeconds(exp.EtaSeconds)));
                ImGui.Spacing();
                if (ImGui.Button($"{L10n.BtnCancel}##CancelExport", UiTheme.S(140f, 34f)))
                {
                    exp.Cancel();
                    CleanupExport(deletePartial: true);
                }
            }
            else if (!string.IsNullOrEmpty(exp.ErrorMessage))
            {
                ImGui.TextColored(UiTheme.AccentRed, L10n.ExportError(exp.ErrorMessage));
                ImGui.Spacing();
                if (ImGui.Button($"{L10n.BtnClose}##CloseExportErr", UiTheme.S(120f, 34f)))
                    CleanupExport(deletePartial: false);
            }
            else
            {
                ImGui.TextColored(UiTheme.AccentGreen, L10n.ExportDone(exp.ElapsedSeconds, exp.RenderFps));
                ImGui.Spacing();
                ImGui.TextWrapped(exp.OutputPath);
                ImGui.Spacing();
                if (UiTheme.PrimaryButton($"{L10n.BtnOpenVideo}##OpenVideo", UiTheme.S(150f, 34f)))
                {
                    try { Process.Start(new ProcessStartInfo(exp.OutputPath) { UseShellExecute = true }); }
                    catch (Exception ex) { _errorMessage = ex.Message; }
                }
                ImGui.SameLine();
                if (UiTheme.SecondaryButton($"{L10n.BtnOpenFolder}##OpenFolder", UiTheme.S(150f, 34f)))
                {
                    try { Process.Start("explorer.exe", $"/select,\"{exp.OutputPath}\""); }
                    catch (Exception ex) { _errorMessage = ex.Message; }
                }
                ImGui.SameLine();
                if (ImGui.Button($"{L10n.BtnClose}##CloseExportDone", UiTheme.S(110f, 34f)))
                    CleanupExport(deletePartial: false);
            }
            ImGui.EndPopup();

            if (!open && _exporter != null)
            {
                if (!exp.IsCompleted && !exp.IsCancelled)
                {
                    exp.Cancel();
                    CleanupExport(deletePartial: true);
                }
                else
                {
                    CleanupExport(deletePartial: false);
                }
            }
        }
        else if (!open && _exporter != null)
        {
            var exp = _exporter;
            if (!exp.IsCompleted && !exp.IsCancelled)
            {
                exp.Cancel();
                CleanupExport(deletePartial: true);
            }
            else
            {
                CleanupExport(deletePartial: false);
            }
        }
    }

    private string GetOutputPath(bool queue)
    {
        string fileName = string.IsNullOrWhiteSpace(_outputFileName) ? "render.mp4" : _outputFileName;
        if (!fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) fileName += ".mp4";
        string baseOut = Path.Combine(_settings.OutputFolder, fileName);
        return queue || _trimEnabled ? UniqueOutputPath(baseOut, _trimEnabled) : baseOut;
    }

    private string UniqueOutputPath(string baseOut, bool checkDisk)
    {
        string uniqueOut = baseOut;
        int suffix = 2;
        while ((checkDisk && File.Exists(uniqueOut)) ||
               _renderQueue.Any(q => string.Equals(q.OutputPath, uniqueOut, StringComparison.OrdinalIgnoreCase)))
        {
            uniqueOut = Path.Combine(
                Path.GetDirectoryName(baseOut) ?? _settings.OutputFolder,
                $"{Path.GetFileNameWithoutExtension(baseOut)}_{suffix}{Path.GetExtension(baseOut)}");
            suffix++;
        }
        return uniqueOut;
    }

    private void AddCurrentReplayToQueue()
    {
        if (_selectedReplay == null || string.IsNullOrEmpty(_selectedReplay.FilePath) || string.IsNullOrEmpty(_selectedReplayBeatmapPath))
            return;

        string uniqueOut = GetOutputPath(queue: true);
        string blurSuffix = _settings.MotionBlurSamples > 1 ? $" · {_settings.MotionBlurSamples}x" : string.Empty;
        string label = $"{_selectedReplay.PlayerName} - {_selectedReplayTitle} ({_settings.VideoHeight}p{_settings.Fps}{blurSuffix})";
        if (_trimEnabled) label = $"{ClipDescription()} · {label}";
        var (trimStartSec, trimMaxDurSec) = GetCurrentTrimRange();
        _renderQueue.Add(new RenderQueueItem(
            _selectedReplay.FilePath,
            _selectedReplayBeatmapPath,
            label, uniqueOut, trimStartSec, trimMaxDurSec, _settings.Snapshot(), _montage.ToArray()));
    }

    private (double startOffsetSec, double? maxDurationSec) GetCurrentTrimRange()
    {
        if (!_trimEnabled) return (0.0, null);
        return (_trimStartSec, _trimEndSec > _trimStartSec ? _trimEndSec - _trimStartSec : null);
    }

    private void FindBestMomentAsync()
    {
        if (_selectedReplay == null || string.IsNullOrEmpty(_selectedReplayBeatmapPath) || _findingHighlight)
            return;

        _findingHighlight = true;
        Replay capturedReplay = _selectedReplay;
        string capturedMapPath = _selectedReplayBeatmapPath;

        Task.Run(() =>
        {
            var map = BeatmapParser.ParseFile(capturedMapPath);
            var diff = DifficultyMods.PrepareBeatmapForMods(map, capturedReplay.Mods);
            var sim = HitSimulator.Simulate(map, capturedReplay, diff);
            return HighlightFinder.FindBestWindow(map, capturedReplay, diff, sim);
        }).ContinueWith(t =>
        {
            _uiActions.Enqueue(() =>
            {
                _findingHighlight = false;
                if (!ReferenceEquals(_selectedReplay, capturedReplay) || _selectedReplayBeatmapPath != capturedMapPath) return;
                if (!t.IsCompletedSuccessfully)
                {
                    _errorMessage = t.Exception?.GetBaseException().Message ?? L10n.UnknownError;
                    return;
                }

                _montage = [];
                var win = t.Result;
                if (win.IsFullReplay)
                {
                    _trimEnabled = false;
                    _trimStartSec = 0;
                    _trimEndSec = 0;
                    SetStatus(L10n.StatusBestMomentFull);
                }
                else
                {
                    _trimEnabled = true;
                    _trimStartSec = win.StartSec;
                    _trimEndSec = win.EndSec;
                    string sTxt = $"{win.StartSec / 60}:{win.StartSec % 60:D2}";
                    string eTxt = $"{win.EndSec / 60}:{win.EndSec % 60:D2}";
                    SetStatus(L10n.StatusBestMomentFound(sTxt, eTxt));
                }
            });
        });
    }

    private void StartBatchQueue()
    {
        if (_renderQueue.Count == 0 || _mode != AppMode.Launcher) return;
        _activeQueueRun.Clear();
        foreach (var item in _renderQueue)
            _activeQueueRun.Enqueue(item);
        _isRenderingQueue = true;
        _queueCurrentIndex = 0;
        _queueTotalCount = _activeQueueRun.Count;
        StartNextQueueItem();
    }

    private void StartNextQueueItem()
    {
        if (_activeQueueRun.Count == 0)
        {
            _isRenderingQueue = false;
            _mode = AppMode.Launcher;
            return;
        }

        var item = _activeQueueRun.Dequeue();
        _queueCurrentIndex++;
        _mode = AppMode.Preparing;
        _pendingActionIsExport = true;
        _prepareStatus = $"{L10n.QueueItemProgress(_queueCurrentIndex, _queueTotalCount)} · {L10n.StatusPreparingSession}";
        _errorMessage = string.Empty;

        Prepare(item, null, true);
    }

    private void StartSessionAsync(bool export)
    {
        if (_selectedReplay == null || string.IsNullOrEmpty(_selectedReplayBeatmapPath)) return;
        _isRenderingQueue = false;
        _activeQueueRun.Clear();
        _mode = AppMode.Preparing;
        _pendingActionIsExport = export;
        _prepareStatus = L10n.StatusPreparingSession;
        _errorMessage = string.Empty;
        var (start, length) = ValidTrim ? GetCurrentTrimRange() : (0.0, (double?)null);
        Prepare(new RenderQueueItem(_selectedReplay.FilePath, _selectedReplayBeatmapPath, "",
            export ? GetOutputPath(false) : "", start, length, _settings.Snapshot(), _montage.ToArray()),
            _selectedReplay, export);
    }

    private static string CacheKey(RenderQueueItem item, string? skinDir)
    {
        var cfg = item.Settings;
        static string Stamp(string path) => $"{path}:{File.GetLastWriteTimeUtc(path).Ticks}";
        static string Assets(string? dir) => Directory.Exists(dir)
            ? string.Join("|", Directory.EnumerateFiles(dir).OrderBy(f => f).Select(Stamp)) : "";
        return string.Join("|", Stamp(item.ReplayPath), Stamp(item.BeatmapPath), skinDir,
            Assets(Path.GetDirectoryName(item.BeatmapPath)), Assets(skinDir),
            cfg.UseBeatmapSkin, cfg.UseBeatmapHitsounds, cfg.MusicVolume, cfg.HitsoundVolume);
    }

    private void Prepare(RenderQueueItem item, Replay? selected, bool export)
    {
        var cached = _activeSession;
        var cfg = item.Settings;
        string? skinDir = string.IsNullOrEmpty(cfg.SelectedSkin) || string.IsNullOrEmpty(cfg.OsuPath)
            ? null : Path.Combine(cfg.OsuPath, "Skins", cfg.SelectedSkin);
        Task.Run(() =>
        {
            string key = CacheKey(item, skinDir);
            var reuse = cached?.CacheKey == key ? cached : null;
            var replay = selected ?? reuse?.Replay ?? ReplayParser.ParseFile(item.ReplayPath);
            var map = reuse?.Map ?? BeatmapParser.ParseFile(item.BeatmapPath);
            var diff = reuse?.Difficulty ?? DifficultyMods.PrepareBeatmapForMods(map, replay.Mods);
            var sim = reuse?.Simulation ?? HitSimulator.Simulate(map, replay, diff);
            if (reuse == null) PpTimeline.PopulatePp(map, replay.Mods, sim);
            var skinData = reuse?.SkinData ?? SkinLoader.LoadSkin(skinDir, map.DirectoryPath, cfg.UseBeatmapSkin);
            var audio = reuse?.Audio ?? AudioMixer.Mix(map, sim, replay.Mods, diff.PreemptMs, skinDir,
                cfg.MusicVolume, cfg.HitsoundVolume, cfg.UseBeatmapHitsounds, skinData.Config.LayeredHitSounds,
                replayEndBeatmapMs: replay.Frames.Count > 0 ? replay.Frames[^1].Time : null);

            string? wavPath = null;
            string? resolvedCodec = null;
            EditTimeline? edit = null;
            if (export)
            {
                double length = audio.DurationRealMs / 1000;
                double available = length - item.StartOffsetRealSec;
                if (cfg.FadeEdges || item.Cuts.Length > 0)
                    edit = new EditTimeline(length, item.Cuts.Length > 0 ? ShortsFinder.Merge(item.Cuts) :
                        [new Cut(item.StartOffsetRealSec, Math.Min(item.MaxDurationRealSec ?? available, available))], cfg.FadeEdges);
                resolvedCodec = VideoExporter.ResolveCodec(cfg.Codec);
                wavPath = Path.Combine(Path.GetTempPath(), $"osurender_{Guid.NewGuid():N}.wav");
                try
                {
                    if (edit != null) audio.WriteWav(wavPath, 0, edit.Duration, edit);
                    else audio.WriteWav(wavPath, item.StartOffsetRealSec, item.MaxDurationRealSec);
                }
                catch
                {
                    try { File.Delete(wavPath); } catch { }
                    throw;
                }
            }

            return new PreparedSession
            {
                Map = map, Replay = replay, Difficulty = diff, Simulation = sim, SkinData = skinData,
                Audio = audio, TempWavPath = wavPath, ResolvedCodec = resolvedCodec,
                VideoWidth = cfg.VideoWidth, VideoHeight = cfg.VideoHeight, Fps = cfg.Fps,
                Codec = cfg.Codec, Quality = cfg.Quality, MotionBlurSamples = cfg.MotionBlurSamples,
                OutputPath = item.OutputPath, StartOffsetRealSec = item.StartOffsetRealSec,
                MaxDurationRealSec = item.MaxDurationRealSec, Settings = cfg,
                Edit = edit, Cuts = item.Cuts, CacheKey = key
            };
        }).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                lock (_sync) _pendingPrepared = t.Result;
            }
            else
            {
                string err = t.Exception?.GetBaseException().Message ?? L10n.ErrSessionPrepare;
                _uiActions.Enqueue(() =>
                {
                    _isRenderingQueue = false;
                    _activeQueueRun.Clear();
                    _errorMessage = err;
                    _mode = AppMode.Launcher;
                });
            }
        });
    }

    public void PumpPendingActivation()
    {
        while (_uiActions.TryDequeue(out var uiAction))
            uiAction();

        // Launch downloaded update installer on main thread and close cleanly
        string? installerPath = Interlocked.Exchange(ref _pendingInstallerPath, null);
        if (!string.IsNullOrEmpty(installerPath))
        {
            try
            {
                AppUpdater.LaunchSilentInstaller(installerPath);
                if (_mode == AppMode.Preview)
                    ExitPreview();
                _window.Close();
                return;
            }
            catch (Exception ex)
            {
                _downloadingUpdate = false;
                _updateError = L10n.UpdateDownloadFailed(ex.Message);
                _errorMessage = _updateError;
            }
        }

        // Upload beatmap cover thumbnail on GL thread when ready
        string? pendingBg;
        lock (_sync)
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
        lock (_sync)
        {
            session = _pendingPrepared;
            _pendingPrepared = null;
        }
        if (session == null) return;

        ClosePreviewWindow();

        _activeSession = session;

        if (_pendingActionIsExport)
        {
            _activeSkinRes?.Dispose();
            _activeSkinRes = new SkinResources(_gl, session.SkinData);

            _scene.LoadSession(
                session.Map,
                session.Replay,
                session.Difficulty,
                session.Simulation,
                _activeSkinRes,
                session.Settings,
                session.Audio.StartBeatmapMs,
                session.Audio.EndBeatmapMs);

            string outPath = !string.IsNullOrEmpty(session.OutputPath)
                ? session.OutputPath
                : Path.Combine(_settings.OutputFolder, string.IsNullOrWhiteSpace(_outputFileName) ? "render.mp4" : _outputFileName);
            // A saved queue may be run again after an earlier clip has been written.
            if ((session.Cuts.Length > 0 || session.StartOffsetRealSec > 0 || session.MaxDurationRealSec.HasValue) && File.Exists(outPath))
                outPath = UniqueOutputPath(outPath, checkDisk: true);
            _lastExportedFile = outPath;
            try
            {
                _exporter = new VideoExporter(
                    _gl, _scene, session.Audio,
                    session.VideoWidth > 0 ? session.VideoWidth : _settings.VideoWidth,
                    session.VideoHeight > 0 ? session.VideoHeight : _settings.VideoHeight,
                    session.Fps > 0 ? session.Fps : _settings.Fps,
                    session.Codec,
                    session.Quality > 0 ? session.Quality : _settings.Quality,
                    outPath,
                    maxDurationRealSec: session.MaxDurationRealSec,
                    startOffsetRealSec: session.StartOffsetRealSec,
                    preWrittenWavPath: session.TempWavPath,
                    preWrittenWavIsTrimmed: true,
                    preResolvedCodec: session.ResolvedCodec,
                    edit: session.Edit, nvencPreset: session.Settings.NvencPreset,
                    motionBlurSamples: session.MotionBlurSamples > 0 ? session.MotionBlurSamples : _settings.MotionBlurSamples);
                _recordedExportSuccess = false;
                _window.VSync = false;
                _mode = AppMode.Exporting;
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(session.TempWavPath))
                {
                    try { if (File.Exists(session.TempWavPath)) File.Delete(session.TempWavPath); } catch { }
                }
                _exporter = null;
                _window.VSync = true;
                _isRenderingQueue = false;
                _activeQueueRun.Clear();
                _errorMessage = ex.Message;
                _mode = AppMode.Launcher;
            }
        }
        else
        {
            _previewPlayer?.Dispose();
            _previewPlayer = new PreviewPlayer(session.Audio);
            var range = new ClipTimeline(session.Audio.DurationRealMs / 1000, session.Fps,
                session.StartOffsetRealSec, session.MaxDurationRealSec);
            double lastFrame = session.Replay.Frames.Count == 0 ? double.PositiveInfinity : session.Replay.Frames[^1].Time;
            _clipEditor = new ClipEditor(_previewPlayer, range,
                ClipTimeline.BuildGraph(session.Audio, session.Map, session.Simulation, lastFrame));
            _clipEditor.Selected.AddRange(session.Cuts);
            _studio = new StudioPanel(session.Settings, _clipEditor, session.Map, session.Replay, session.Simulation, session.Audio, lastFrame);
            _mode = AppMode.Preview;
            OpenPreviewWindow();
            _previewPlayer.Play();
        }
    }

    private void ExitPreview()
    {
        _studio = null;
        _clipEditor = null;
        _previewPlayer?.Dispose();
        _previewPlayer = null;
        _previewCloseRequested = true;
        _mode = AppMode.Launcher;
    }

    private void CleanupExport(bool deletePartial)
    {
        _isRenderingQueue = false;
        _activeQueueRun.Clear();
        _exporter?.Dispose();
        _exporter = null;
        _window.VSync = true;
        if (deletePartial && !string.IsNullOrEmpty(_lastExportedFile) && File.Exists(_lastExportedFile))
        {
            try { File.Delete(_lastExportedFile); } catch { }
        }
        _mode = AppMode.Launcher;
    }

    public bool RenderPreviewFrameForScreenshot(double timeMs, string? overrideSkinName = null)
    {
        if (_selectedReplay == null || string.IsNullOrEmpty(_selectedReplayBeatmapPath)) return false;

        string? skinName = !string.IsNullOrEmpty(overrideSkinName) ? overrideSkinName : _settings.SelectedSkin;
        string? skinDir = string.IsNullOrEmpty(skinName) || string.IsNullOrEmpty(_settings.OsuPath)
            ? null
            : Path.Combine(_settings.OsuPath, "Skins", skinName);

        var map = BeatmapParser.ParseFile(_selectedReplayBeatmapPath);
        var diff = DifficultyMods.PrepareBeatmapForMods(map, _selectedReplay.Mods);
        var sim = HitSimulator.Simulate(map, _selectedReplay, diff);
        PpTimeline.PopulatePp(map, _selectedReplay.Mods, sim);
        var skinData = SkinLoader.LoadSkin(skinDir, map.DirectoryPath, _settings.UseBeatmapSkin);
        using var skinRes = new SkinResources(_gl, skinData);

        double startMs = map.HitObjects.Count > 0 ? map.HitObjects[0].Time - 2000.0 : 0.0;
        double endMs = map.HitObjects.Count > 0 ? map.HitObjects[^1].EndTime + 2000.0 : 10000.0;

        _scene.LoadSession(map, _selectedReplay, diff, sim, skinRes, _settings, startMs, endMs);

        // If requested timeMs <= 0, pick a lively moment ~25% into the map
        double targetMs = timeMs > 0 ? timeMs : (map.HitObjects.Count > 0 ? map.HitObjects[Math.Min(map.HitObjects.Count - 1, map.HitObjects.Count / 4)].Time - 40.0 : 5000.0);
        int w = Math.Max(1, _window.FramebufferSize.X);
        int h = Math.Max(1, _window.FramebufferSize.Y);
        _scene.Draw(targetMs, 0, w, h);
        return true;
    }

    public void Dispose()
    {
        try { _updateCts?.Cancel(); } catch { }
        _updateCts?.Dispose();
        ClosePreviewWindow();
        _cardBgTexture?.Dispose();
        _previewPlayer?.Dispose();
        _exporter?.Dispose();
        _activeSkinRes?.Dispose();
        _scene.Dispose();
    }
}
