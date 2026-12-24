using System.Globalization;
using OsuRender.Core.Settings;

namespace OsuRender.App.Ui;

public static class L10n
{
    public static string CurrentLanguage { get; private set; } = "en";
    public static bool IsRussian => string.Equals(CurrentLanguage, "ru", StringComparison.OrdinalIgnoreCase);

    public static void SetLanguage(string? lang)
    {
        CurrentLanguage = string.Equals(lang?.Trim(), "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
    }

    private static string Pick(string en, string ru) => IsRussian ? ru : en;

    // Crash dialog
    public static string CrashTitle => Pick("OsuRender — Error", "OsuRender — Ошибка");
    public static string CrashMessage(string message) => Pick(
        $"Failed to start OsuRender:\n\n{message}\n\nDetails were saved to crash.log",
        $"Ошибка запуска OsuRender:\n\n{message}\n\nПодробности записаны в crash.log");

    // Sidebar & navigation
    public static string NavHeader => Pick("NAVIGATION", "НАВИГАЦИЯ");
    public static string NavReplays => Pick("Replays & Beatmaps", "Реплеи и карты");
    public static string NavSkin => Pick("Skin", "Скин");
    public static string NavVideo => Pick("Video & Codec", "Видео и кодек");
    public static string NavVisuals => Pick("Visuals, Audio & HUD", "Вид, звук и HUD");

    public static string PresetHeader => Pick("CURRENT PRESET", "ТЕКУЩИЙ ПРЕСЕТ");
    public static string PresetBgAudio(float dimPct, float musicPct, float hsPct) => Pick(
        $"Dim {dimPct:0}% · {musicPct:0}% / {hsPct:0}%",
        $"Фон {dimPct:0}% · {musicPct:0}% / {hsPct:0}%");
    public static string BtnSaveDefaultShort => Pick("Save as default", "Сохранить по умолч.");
    public static string BtnCheckUpdates => Pick("Check updates", "Обновления");
    public static string BtnCheckingUpdates => Pick("Checking...", "Проверка...");

    // Codecs
    public static string CodecShort(VideoCodecType codec) => codec switch
    {
        VideoCodecType.H264Nvenc => "NVENC H.264",
        VideoCodecType.Av1Nvenc => "NVENC AV1",
        VideoCodecType.HevcNvenc => "NVENC HEVC",
        VideoCodecType.H264Amf => "AMD AMF H.264",
        VideoCodecType.HevcAmf => "AMD AMF HEVC",
        VideoCodecType.H264Qsv => "Intel QSV H.264",
        VideoCodecType.HevcQsv => "Intel QSV HEVC",
        VideoCodecType.LibX264 => "CPU x264",
        _ => Pick("Auto (HW)", "Авто (GPU)")
    };

    // Update banner & status
    private static string FormatTag(string tag) =>
        tag.StartsWith('v') || tag.StartsWith('V') ? tag : $"v{tag}";

    public static string UpdateAvailable(string tag) => Pick(
        $"Update available: {FormatTag(tag)}",
        $"Доступно обновление: {FormatTag(tag)}");
    public static string BtnUpdateNow => Pick("Update now", "Обновить");
    public static string BtnWhatsNew => Pick("What's new", "Что нового");
    public static string UpdateDownloadingProgress(string tag, double pct, double dlMb, double totalMb) => Pick(
        string.Create(CultureInfo.InvariantCulture, $"Downloading {FormatTag(tag)}... {pct:0}% ({dlMb:0} / {totalMb:0} MB)"),
        string.Create(CultureInfo.InvariantCulture, $"Загрузка {FormatTag(tag)}... {pct:0}% ({dlMb:0} / {totalMb:0} МБ)"));
    public static string UpdateDownloadingIndeterminate(string tag, double dlMb) => Pick(
        string.Create(CultureInfo.InvariantCulture, $"Downloading {FormatTag(tag)}... ({dlMb:0} MB)"),
        string.Create(CultureInfo.InvariantCulture, $"Загрузка {FormatTag(tag)}... ({dlMb:0} МБ)"));
    public static string UpdateUpToDate(string ver) => Pick(
        $"You're on the latest version (v{ver}).",
        $"У вас установлена последняя версия (v{ver}).");
    public static string UpdateCheckFailed => Pick(
        "Could not check for updates.",
        "Не удалось проверить обновления.");
    public static string UpdateDownloadFailed(string err) => Pick(
        $"Update download failed: {err}",
        $"Ошибка загрузки обновления: {err}");
    public static string UpdateCancelled => Pick(
        "Update download cancelled.",
        "Загрузка обновления отменена.");
    public static string UpdateLaunchingInstaller => Pick(
        "Launching installer...",
        "Запуск установщика...");

    // Footer
    public static string BtnPreview => Pick("Preview", "Предпросмотр");
    public static string BtnRenderMp4 => Pick("Render to MP4", "Рендер в MP4");

    // Preview overlay
    public static string PreviewWindowTitle => Pick("OsuRender - Preview & trim", "OsuRender - Предпросмотр и обрезка");
    public static string PreviewPause => Pick("Pause", "Пауза");
    public static string PreviewPlay => Pick("Play", "Играть");
    public static string ClipStart => Pick("In  [I]", "От  [I]");
    public static string ClipEnd => Pick("Out  [O]", "До  [O]");
    public static string ClipLoop => Pick("Loop  [L]", "Повтор  [L]");
    public static string ClipReset => Pick("Reset", "Сброс");
    public static string ClipCancel => Pick("Cancel", "Отмена");
    public static string ClipApply => Pick("Apply", "Применить");
    public static string ClipEditor => Pick("Edit clip", "Обрезать");
    public static string ClipRange => Pick("Clip", "Отрезок");
    public static string ClipFull => Pick("Full replay", "Весь реплей");
    public static string ClipToEnd => Pick("end", "конец");
    public static string ClipInvalid => Pick("Check the start and end times.", "Проверьте начало и конец отрезка.");
    public static string ClipChanged => Pick("Replay changed. The trim was not applied.", "Реплей изменился. Обрезка не применена.");
    public static string ClipHint => Pick(
        "Drag the pink edges to trim. Bars show note density, red dots mark misses.",
        "Тяните розовые края для обрезки. Столбцы показывают плотность нот, красные точки отмечают промахи.");
    public static string ClipKeys => Pick("Space   Play / pause    |    Arrows   ±5 s    |    [,] [.]   One frame",
        "Пробел   Пауза    |    Стрелки   ±5 с    |    [,] [.]   По кадрам");

    // Replays tab
    public static string LabelOsuFolder => Pick("osu! folder:", "Папка osu!:");
    public static string BtnBrowse => Pick("Browse...", "Обзор...");
    public static string BtnRefresh => Pick("Refresh", "Обновить");
    public static string BtnOpenOsr => Pick("Open .osr...", "Открыть .osr...");
    public static string BtnOpenOszOsu => Pick("Open .osz / .osu...", "Открыть .osz / .osu...");
    public static string DragDropHint => Pick(
        "Drag & drop .osr / .osz / .osu files into this window",
        "Перетащите .osr / .osz / .osu прямо в окно программы");
    public static string DialogFilterOsr => Pick("osu! Replay (*.osr)|*.osr", "Реплей osu! (*.osr)|*.osr");
    public static string DialogFilterBeatmap => Pick("osu! Beatmap (*.osz;*.osu)|*.osz;*.osu", "Карта osu! (*.osz;*.osu)|*.osz;*.osu");
    public static string SearchReplaysHint => Pick(
        "Search by beatmap, player or mods...",
        "Поиск по названию карты, игроку или модам...");
    public static string SortDate => Pick("Sort: Date", "Сорт: Дата");
    public static string SortAccuracy => Pick("Sort: Accuracy", "Сорт: Точность");
    public static string SortStars => Pick("Sort: Stars", "Сорт: Звёзды");
    public static string SortTitle => Pick("Sort: Title", "Сорт: Название");
    public static string ChkScanAutosaved => Pick("Include Data\\r autosaved", "Включать автосейвы (Data\\r)");
    public static string TileMissLabel => Pick("MISS", "ПРОМАХ");
    public static string LoadingReplays => Pick("Loading replay list...", "Загрузка списка реплеев...");
    public static string NoReplaysFound => Pick(
        "No .osr files found in Replays folder.",
        "В папке Replays пока нет .osr файлов.");
    public static string SelectReplayPrompt => Pick(
        "Select a replay on the left or drag & drop an .osr file here.",
        "Выберите реплей слева или перетащите .osr файл в окно.");
    public static string StatAccuracy => Pick("ACCURACY", "ТОЧНОСТЬ");
    public static string StatMaxCombo => Pick("MAX COMBO", "МАКС. КОМБО");
    public static string LabelScore(int score) => Pick(
        string.Create(CultureInfo.InvariantCulture, $"Score: {score:N0}"),
        string.Create(CultureInfo.InvariantCulture, $"Счёт: {score:N0}"));
    public static string LabelPp(double pp) => Pick(
        string.Create(CultureInfo.InvariantCulture, $"PP: {pp:0} pp"),
        string.Create(CultureInfo.InvariantCulture, $"PP: {pp:0} pp"));
    public static string LabelPpPending => "PP: ...";
    public static string LabelDuration(string mmss) => Pick($"Duration: {mmss}", $"Длительность: {mmss}");
    public static string LabelDurationPending => Pick("Duration: ...", "Длительность: ...");
    public static string LabelDate(DateTime localTime) => Pick(
        $"Date: {localTime.ToString("yyyy-MM-dd HH\\:mm", CultureInfo.InvariantCulture)}",
        $"Дата: {localTime.ToString("yyyy-MM-dd HH\\:mm", CultureInfo.InvariantCulture)}");
    public static string BadgeMapFound => Pick(
        "Beatmap found · ready to render",
        "Карта найдена · готово к рендеру");
    public static string BadgeMapMissing => Pick(
        "Beatmap missing · drop .osz/.osu",
        "Карта не найдена · перетащите .osz/.osu");
    public static string BeatmapNotFoundMd5(string md5) => Pick(
        $"Beatmap not found (MD5: {md5})",
        $"Карта не найдена (MD5: {md5})");

    // Status & errors
    public static string StatusScanningLibrary => Pick("Scanning osu! library...", "Сканирую библиотеку osu!...");
    public static string StatusLibraryReady(int replays, int skins, int maps) => Pick(
        $"Library ready: {replays} replays · {skins} skins · {maps:N0} maps",
        $"Библиотека готова: {replays} реплеев · {skins} скинов · {maps:N0} карт");
    public static string ErrLibraryLoad => Pick("Failed to load osu! library", "Ошибка загрузки osu!");
    public static string ErrOnlyStandard => Pick("Only osu!standard mode is supported.", "Поддерживается только режим osu!standard.");
    public static string StatusReplayLoaded(string fileName) => Pick($"Loaded replay: {fileName}", $"Загружен реплей: {fileName}");
    public static string StatusOszExtracted(int count) => Pick($"Extracted .osz: {count} difficulties.", $"Распакован .osz: {count} сложностей.");
    public static string StatusBeatmapLoaded(string title) => Pick($"Loaded beatmap: {title}", $"Загружена карта: {title}");
    public static string ErrFileRead(string message) => Pick($"Failed to read file: {message}", $"Ошибка чтения файла: {message}");
    public static string StatusSavedAllDefaults => Pick(
        "All current settings (skin, video, audio, HUD) saved as default profile!",
        "Все текущие настройки (скин, видео, звук, HUD) сохранены как профиль по умолчанию!");
    public static string StatusLoadedUserDefaults => Pick(
        "Loaded your saved default settings.",
        "Загружены ваши сохранённые настройки по умолчанию.");
    public static string StatusResetFactoryDefaults => Pick(
        "Reset to factory defaults (dim 90%, music 70%, hitsounds 50%).",
        "Сброшено к заводским настройкам (фон 90%, музыка 70%, хитсаунды 50%).");
    public static string StatusDefaultSkinSaved(string skin) => Pick(
        $"Default skin saved: {skin}",
        $"Скин по умолчанию сохранён: {skin}");
    public static string StatusPreparingSession => Pick(
        "Loading beatmap, simulating hits, calculating PP and mixing audio...",
        "Загрузка карты, симуляция попаданий, расчёт PP и сведение звука...");
    public static string ErrSessionPrepare => Pick("Failed to prepare session", "Ошибка подготовки сессии");

    // Skin tab
    public static string SkinTitle => Pick("osu! Skin", "Скин osu!");
    public static string SkinInstalledLabel => Pick("Installed skin from Skins folder:", "Установленный скин из папки Skins:");
    public static string SkinNoneSelected => Pick("(none selected)", "(не выбран)");
    public static string BadgeDefaultSkin => Pick("Default skin", "Скин по умолчанию");
    public static string BtnSetDefaultSkin => Pick("Set as default skin", "Сделать скином по умолчанию");
    public static string SkinsFoundNote(int count) => Pick(
        $"Skins found: {count}. Your selected skin is automatically remembered between launches.",
        $"Найдено скинов: {count}. Выбранный скин автоматически запоминается между запусками.");
    public static string SavedDefaultSkin(string skin) => Pick(
        $"Saved default skin: {skin}",
        $"Сохранённый скин по умолчанию: {skin}");
    public static string SkinBeatmapResources => Pick("Beatmap resources", "Ресурсы самой карты");
    public static string ChkUseBeatmapSkin => Pick(
        "Use beatmap skin (if present in beatmap folder)",
        "Использовать скин карты (если есть в папке карты)");
    public static string ChkUseBeatmapHitsounds => Pick("Use beatmap hitsounds", "Использовать хитсаунды карты");

    // Video tab
    public static string VideoTitle => Pick("Video & Export Settings", "Параметры видео и экспорта");
    public static string LabelResolution => Pick("Resolution", "Разрешение");
    public static string ResCustom => Pick("Custom", "Своё");
    public static string LabelWidth => Pick("Width", "Ширина");
    public static string LabelHeight => Pick("Height", "Высота");
    public static string LabelFps => Pick("Frame rate (FPS)", "Частота кадров (FPS)");
    public static string LabelCodecQuality => Pick("Codec & Quality", "Кодек и качество");
    public static string SliderQuality => Pick("Quality (CQ/CRF)", "Качество (CQ/CRF)");
    public static string LabelOutputFolder => Pick("Folder", "Папка");
    public static string BtnChooseFolder => Pick("Choose...", "Выбрать...");
    public static string BtnOpenOutputFolder => Pick("Open folder", "Открыть папку");
    public static string LabelOutputFile => Pick("File", "Файл");
    public static string LabelTrim => Pick("Trim (sec)", "Обрезка (сек)");
    public static string LabelTrimFrom => Pick("Start", "От");
    public static string LabelTrimTo => Pick("End (0 = full)", "До (0 = конец)");
    public static string BtnBestMoment => Pick("Best moment", "Лучший момент");
    public static string StatusBestMomentFound(string start, string end) => Pick(
        $"Best moment selected: {start} - {end}",
        $"Выбран лучший момент: {start} - {end}");
    public static string StatusBestMomentFull => Pick(
        "Replay is already under 58s — full replay selected.",
        "Реплей уже короче 58 с — выбран целиком.");
    public static string LabelRecentExports => Pick("Recent renders", "Недавние рендеры");
    public static string BtnOpenShort => Pick("Open", "Открыть");
    public static string BtnFolderShort => Pick("Folder", "Папка");
    public static string LabelPresets => Pick("Quick Presets", "Быстрые пресеты");
    public static string LabelMotionBlur => Pick("Motion Blur", "Размытие в движении");
    public static string MotionBlurOff => Pick("Off (1x)", "Выкл (1x)");
    public static string BtnAddToQueue => Pick("+ Queue", "+ В очередь");
    public static string BtnRenderQueue(int count) => Pick($"Render Queue ({count})", $"Рендер очереди ({count})");
    public static string BtnClearQueue => Pick("Clear", "Очистить");
    public static string QueueTitle(int count) => Pick($"Batch Queue ({count})", $"Очередь рендера ({count})");
    public static string QueueEmpty => Pick("Queue is empty — select a replay and click + Queue.", "Очередь пуста — выберите реплей и нажмите + В очередь.");
    public static string QueueItemProgress(int current, int total) => Pick($"Queue item {current} / {total}", $"Очередь: {current} / {total}");
    public static string UnknownError => Pick("Unknown error", "Неизвестная ошибка");

    // Visuals tab
    public static string VisualsTitle => Pick("Visuals, Audio & HUD", "Внешний вид, звук и HUD");
    public static string CardPlayfield => Pick("Playfield", "Игровое поле");
    public static string SliderBgDim => Pick("Background dim: %.0f%%", "Затемнение фона: %.0f%%");
    public static string SliderBodyOpacity => Pick("Slider opacity: %.0f%%", "Прозрачность слайдеров: %.0f%%");
    public static string SliderCursorSize => Pick("Cursor size: %.2fx", "Размер курсора: %.2fx");
    public static string SliderCursorTrail => Pick("Cursor trail: %.2fx", "Длина следа: %.2fx");
    public static string LabelTrailStyle => Pick("Trail style:", "Хвост курсора:");
    public static string TrailOsuAuthentic => Pick("osu! Authentic", "Как в osu!");
    public static string TrailContinuous => Pick("Continuous", "Сплошной");
    public static string ChkSnakingSliders => Pick("Snaking sliders", "Snaking слайдеры");
    public static string ChkSnakingOutSliders => Pick("Snaking-out", "Сворачивать хвост");
    public static string CardAudioProfile => Pick("Audio & Default Profile", "Звук и профиль по умолчанию");
    public static string SliderMusicVol => Pick("Music volume: %.0f%%", "Громкость музыки: %.0f%%");
    public static string SliderHitsoundVol => Pick("Hitsound volume: %.0f%%", "Громкость хитсаундов: %.0f%%");
    public static string BtnSaveAllDefaults => Pick("Save all as default", "Сохранить всё по умолчанию");
    public static string BtnLoadMyDefaults => Pick("Load my defaults", "Загрузить мои");
    public static string BtnFactoryDefaults => Pick("Factory (90% / 70% / 50%)", "Заводские (90% / 70% / 50%)");
    public static string ChkCheckUpdatesStartup => Pick("Check for updates on startup", "Проверять обновления при запуске");
    public static string CardHud => Pick("HUD Elements", "Элементы HUD");
    public static string ChkShowHud => Pick("Show HUD", "Показывать HUD целиком");
    public static string ChkScore => Pick("Score", "Счёт");
    public static string ChkCombo => Pick("Combo", "Комбо");
    public static string ChkAccuracy => Pick("Accuracy", "Точность");
    public static string ChkHpBar => Pick("HP Bar", "HP-бар");
    public static string ChkHitError => "Hit Error Meter";
    public static string ChkKeyOverlay => Pick("Key Overlay", "Нажатия клавиш");
    public static string ChkLivePp => "Live PP";
    public static string ChkMods => Pick("Mods", "Моды");
    public static string ChkPlayerName => Pick("Player & Beatmap Name", "Имя игрока и карты");
    public static string ChkProgressBar => Pick("Progress Bar", "Прогресс-бар");
    public static string ChkStrainGraph => Pick("Strain Graph", "График сложности");
    public static string ChkHitCounters => Pick("Hit Counters (100/50/Miss)", "Счётчики (100/50/Miss)");

    // Results screen
    public static string ResultsPlayedBy(string player, string mods) => Pick(
        $"Played by {player}   |   Mods: {mods}",
        $"Игрок: {player}   |   Моды: {mods}");
    public static string ResultsScore => Pick("Score", "Счёт");
    public static string ResultsMiss => Pick("Miss", "Промахи");
    public static string ResultsMaxCombo => Pick("Max Combo", "Макс. комбо");
    public static string ResultsAccuracy => Pick("Accuracy", "Точность");
    public static string ResultsUnstableRate => Pick("Unstable Rate", "UR");
    public static string ResultsPerformance => Pick("Performance", "PP");

    // Export modal
    public static string ExportModalTitle => Pick("Render Video", "Рендер видео");
    public static string ExportCodecLine(string codec, int w, int h, int fps) => Pick(
        $"Codec: {codec}  ·  {w}×{h} @ {fps} FPS",
        $"Кодек: {codec}  ·  {w}×{h} @ {fps} FPS");
    public static string ExportSpeedEta(double fps, TimeSpan eta) => Pick(
        string.Create(CultureInfo.InvariantCulture, $"Speed: {fps:0} fps   ·   ETA: {eta:mm\\:ss}"),
        string.Create(CultureInfo.InvariantCulture, $"Скорость: {fps:0} fps   ·   Осталось: {eta:mm\\:ss}"));
    public static string ExportError(string err) => Pick($"Error: {err}", $"Ошибка: {err}");
    public static string BtnCancel => Pick("Cancel", "Отмена");
    public static string BtnClose => Pick("Close", "Закрыть");
    public static string ExportDone(double sec, double fps) => Pick(
        string.Create(CultureInfo.InvariantCulture, $"Done in {sec:0}s! ({fps:0} fps)"),
        string.Create(CultureInfo.InvariantCulture, $"Готово за {sec:0} с! ({fps:0} fps)"));
    public static string BtnOpenVideo => Pick("Open video", "Открыть видео");
    public static string BtnOpenFolder => Pick("Open folder", "Открыть папку");
    public static string ErrOutputFileLocked => Pick(
        "Cannot overwrite video: please close the open replay file and try again.",
        "Не удалось перезаписать видео: закройте открытый файл реплея и повторите попытку.");
}
