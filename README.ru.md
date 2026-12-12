<div align="center">

[English](README.md) | **Русский**

# OsuRender

**Автономный рендерер реплеев и предпросмотрщик osu!standard для Windows**

Написан с нуля на C# / .NET 8 с использованием OpenGL 3.3 (Silk.NET), Dear ImGui, NAudio и FFmpeg (NVENC / AMF / QSV / libx264). Рендеринг работает полностью офлайн, с опциональным автообновлением в один клик.

[![CI](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml/badge.svg)](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyamin0/osu-render?color=FF5C9E&label=%D0%A1%D0%BA%D0%B0%D1%87%D0%B0%D1%82%D1%8C)](https://github.com/lyamin0/osu-render/releases/latest)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![OpenGL 3.3](https://img.shields.io/badge/OpenGL-3.3%20Core-5586A4?logo=opengl&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-22C55E.svg)](LICENSE)

<br/>

### [Скачать OsuRender-Setup.exe (Windows x64)](https://github.com/lyamin0/osu-render/releases/latest/download/OsuRender-Setup.exe)
<sub>Один файл установщика · Без прав администратора · .NET 8 и FFmpeg уже внутри · Ярлык на Рабочем столе и в меню «Пуск»</sub>

</div>

---

## Скриншоты

<p align="center">
  <img src="docs/assets/launcher.png" alt="Интерфейс лаунчера OsuRender" width="100%" />
</p>

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/render-1.png" alt="Кадр рендера геймплея 1" width="100%" />
    </td>
    <td width="50%">
      <img src="docs/assets/render-2.png" alt="Кадр рендера геймплея 2" width="100%" />
    </td>
  </tr>
</table>

---

## Возможности

- **Быстрый аппаратный экспорт в MP4 и Motion Blur** — Рендеринг реплеев `.osr` и карт `.osu` / `.osz` в MP4 с разрешением 720p, 1080p, 1440p, 4K, 9:16 Shorts (`1080×1920`) или произвольным и с частотой 30 / 60 / 120 / 144 / 240 FPS. Поддерживается аппаратное кодирование **NVIDIA NVENC**, **AMD AMF** и **Intel QSV** (H.264 / HEVC) через тройную буферизацию OpenGL PBO с автоматическим откатом на **libx264**, а также субкадровый **Motion Blur** (`2x / 4x / 8x` в float16).
- **Быстрые пресеты, очередь рендера и CLI** — Готовые пресеты (`1080p 60`, `1080p 120`, `1440p 60`, `Shorts 9:16`), пакетная очередь **`Batch Queue`** для последовательного рендера нескольких реплеев и консольный режим `--render`.
- **Предпросмотр в реальном времени со звуком WASAPI** — Просмотр любого реплея с синхронизированной музыкой и хитсаундами прямо перед экспортом, с паузой, горячими клавишами и плавной перемоткой перетаскиванием.
- **Современный тёмный High-DPI интерфейс (`EN` / `RU`, CJK)** — Поддержка Per-Monitor v2 DPI и системных CJK-шрифтов (японский, корейский, китайский), английский язык по умолчанию с переключателем `EN | RU`, сортировка реплеев (`Date / Accuracy / Stars / Title`), виртуализированный список, системные диалоги и Drag & Drop (`.osr`, `.osz`, `.osu`).
- **Умное автоопределение библиотеки osu!** — Автоматически находит osu!stable через реестр Windows и сканирование дисков (исключая osu!lazer), поддерживает кастомный `BeatmapDirectory` из `osu!.*.cfg`, читает `osu!.db`, `Songs`, `Replays`, опционально автосейвы `Data\r` и `Skins`.
- **Полная поддержка скинов и точность картинки** — Чтение `skin.ini`, текстур `@2x`, анимированных элементов, комбо-цветов и хитсаундов (плюс процедурный скин), сглаженные слайдеры с прозрачностью тела, snaking-in / snaking-out, выбор стиля хвоста курсора (как в osu! или сплошной), подсветка попаданий и звуковые петли спиннеров/слайдеров.
- **Моды, симуляция и HUD в стиле danser** — Полная визуальная и игровая поддержка `HR`, `HD`, `EZ`, `DT`, `NC`, `HT` и виньетки `FL` Flashlight (плюс значки `NF`, `SO`, `PF`, `SD`, `V2`). Счётчик `Live PP` и индикаторы `100 / 50 / Miss` в левом верхнем углу в стиле danser, график сложности, Hit Error Meter, оверлей клавиш и экран результатов с UR / cv.UR.
- **Уведомления об обновлениях и автообновление в 1 клик** — Автоматическая проверка новых релизов на GitHub при запуске (можно отключить в настройках) и установка обновления прямо из приложения без потери настроек.
- **Сохранение настроек и свой профиль по умолчанию** — Язык интерфейса, выбранный скин, папка osu!, разрешение, FPS, кодек, громкость, затемнение и элементы HUD автоматически сохраняются в `%LOCALAPPDATA%\OsuRender\` и не слетают при обновлениях. Любой скин можно закрепить как скин по умолчанию, а весь набор параметров — сохранить и вернуть в один клик. Заводские значения: затемнение фона 90%, музыка 70%, хитсаунды 50%.
- **Автономный рендеринг** — Не требует аккаунтов, API-ключей или облачных сервисов (проверка обновлений при запуске опциональна и легко отключается).

---

## Производительность и точность

| Категория | Метрика | Результат |
| :--- | :--- | :--- |
| **Скорость экспорта (RTX 4060)** | 1080p @ 60 FPS (`h264_nvenc`) | **~1 850 FPS рендера** (~30× быстрее реального времени) |
| **Скорость экспорта (RTX 4060)** | 720p @ 120 FPS (`h264_nvenc`) | **~4 990 FPS рендера** (~41× быстрее реального времени) |
| **Симуляция попаданий** | Завершённые тестовые реплеи osu!standard | **20 / 23 точно**; **23 / 23 в пределах ≤ 2 нот** |
| **Star Rating (SR)** | Сравнение с `rosu-pp-py` 4.0.2 (`lazer=False`) | **≤ 0.02%** максимальной погрешности |
| **Performance Points (PP)** | Сравнение с `rosu-pp-py` 4.0.2 (`lazer=False`) | **≤ 0.05%** максимальной погрешности |

---

## Быстрый старт

### Вариант 1 — Простая установка для Windows (Рекомендуется)

1. Скачайте **[OsuRender-Setup.exe](https://github.com/lyamin0/osu-render/releases/latest/download/OsuRender-Setup.exe)** со страницы [GitHub Releases](https://github.com/lyamin0/osu-render/releases/latest).
2. Запустите установщик (права администратора, .NET SDK и отдельная установка FFmpeg не требуются).
3. Откройте **OsuRender** с ярлыка на Рабочем столе или из меню «Пуск».

### Вариант 2 — Сборка из исходников

#### Требования

- **Windows 10 / 11 (x64)** с видеокартой, поддерживающей **OpenGL 3.3+**
- **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** (для сборки из исходников)
- Опционально: видеокарта NVIDIA для аппаратного кодирования NVENC (при отсутствии автоматически используется CPU `libx264`)
- Опционально: [Inno Setup 6](https://jrsoftware.org/isinfo.php) для сборки установщика `OsuRender-Setup.exe` через `.\scripts\build-installer.ps1`

#### Сборка автономной версии

```powershell
git clone https://github.com/lyamin0/osu-render.git
cd osu-render

# 1. Скачать FFmpeg (ffmpeg.exe и ffprobe.exe) в tools\ffmpeg\
.\scripts\download-ffmpeg.ps1

# 2. Собрать self-contained релиз для Windows x64 в publish\OsuRender\
.\scripts\build.ps1

# 3. Запустить OsuRender
.\publish\OsuRender\OsuRender.exe
```

### Запуск и тесты при разработке

```powershell
dotnet build OsuRender.sln -c Release
dotnet test OsuRender.sln -c Release --no-build
dotnet run --project src\OsuRender.App -c Release
```

> **Примечание:** Интеграционные тесты используют переменную окружения `OSU_PATH` для поиска локальной установки osu! и автоматически пропускаются, если папка не найдена.

---

## Управление в предпросмотре

| Клавиша / действие | Функция |
| :--- | :--- |
| `Space` | Пауза / Продолжить |
| `Left` / `Right` | Перемотка назад / вперёд на 5 секунд |
| Клик / перетаскивание полосы прогресса | Плавная перемотка к выбранному моменту |
| `Esc` | Выйти из предпросмотра обратно в лаунчер |
| `OsuRender.exe --render --osr ... --osu ... --out ...` | Консольный рендер (`--width`, `--height`, `--fps`, `--codec`, `--motion-blur`) |

---

## Структура проекта

```text
osu-render/
├── src/
│   ├── OsuRender.Core/          # Ядро без зависимостей от OpenGL и UI
│   │   ├── Audio/               # Стерео-микшер 48 кГц (музыка + хитсаунды) и поиск FFmpeg
│   │   ├── Beatmaps/            # Парсер .osu, кривые слайдеров, стекинг, моды и масштабирование
│   │   ├── Difficulty/          # Калькулятор Star Rating и PP, портированный из ppy/osu
│   │   ├── Library/             # Бинарный парсер osu!.db и сканер Songs/Replays/Skins
│   │   ├── Replays/             # LZMA-парсер и генератор .osr
│   │   ├── Settings/            # Хранение настроек и пресетов в JSON
│   │   ├── Simulation/          # Симулятор попаданий, подсчёт очков и таймлайн live PP
│   │   ├── Skinning/            # Парсер skin.ini, загрузчик ресурсов и процедурный скин
│   │   └── Updates/             # Проверка релизов GitHub, скачивание и автообновление
│   └── OsuRender.App/           # Десктопное приложение и движок рендеринга
│       ├── Export/              # Конвейер экспорта: тройной PBO -> FFmpeg (NVENC/x264)
│       ├── Graphics/            # SpriteBatch, MSAA FBO, GPU SliderRenderer, GlTextRenderer
│       ├── Hud/                 # Счёт, точность, комбо, HP, hit error, оверлей клавиш, live PP
│       ├── Preview/             # Плеер реального времени на базе WASAPI (NAudio)
│       ├── Scene/               # PlayfieldScene (фон, объекты, курсор и композитинг HUD)
│       └── Ui/                  # High-DPI лаунчер на Dear ImGui, EN/RU L10n, тёмная тема и DWM
├── installer/
│   └── OsuRender.iss            # Скрипт установщика Inno Setup 6 (EN/RU)
├── tests/
│   └── OsuRender.Tests/         # Тесты xUnit (парсеры, симуляция, PP, скины, аудио, апдейтер)
├── scripts/
│   ├── download-ffmpeg.ps1      # Загрузка сборки FFmpeg (gyan.dev) в tools/ffmpeg/
│   ├── build.ps1                # Скрипт публикации self-contained Release
│   └── build-installer.ps1      # Сборка установщика publish/OsuRender-Setup.exe (Inno Setup 6)
├── docs/
│   ├── ARCHITECTURE.md          # Описание архитектуры и конвейера рендеринга (EN)
│   └── assets/                  # Скриншоты для README
└── .github/workflows/ci.yml     # CI-пайплайн GitHub Actions на Windows
```

Подробная схема архитектуры, конвейера рендеринга, аудио и экспорта описана в [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Текущие ограничения

- **Только osu!standard** — Режимы osu!taiko, osu!catch и osu!mania не поддерживаются.
- **Без сторибордов и видеофонов** — Отображаются статичные фоны карт с настраиваемым затемнением и осветлением на перерывах (breaks).
- **Рендер одного реплея** — Режимы cursor dance и knockout (мульти-реплей) не реализованы.

---

## Благодарности и лицензия

- Проект распространяется под лицензией **[MIT License](LICENSE)**.
- Логика расчёта сложности и PP в `src/OsuRender.Core/Difficulty/` портирована из **[ppy/osu](https://github.com/ppy/osu)** (лицензия MIT).
- Используемые библиотеки и инструменты: **Silk.NET**, **ImGui.NET**, **NAudio**, **StbImageSharp**, **LZMA-SDK**, **FFmpeg**.
- Полный список сторонних компонентов и тексты лицензий приведены в [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
