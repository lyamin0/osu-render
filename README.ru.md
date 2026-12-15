<div align="center">

[English](README.md) | **Русский**

# OsuRender

**Офлайн-рендерер реплеев osu!standard и предпросмотр для Windows**

Превращайте `.osr`-реплеи в MP4, смотрите игровой процесс с синхронизированным звуком и настройте картинку до экспорта.

[![CI](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml/badge.svg)](https://github.com/lyamin0/osu-render/actions/workflows/ci.yml)
[![Последний релиз](https://img.shields.io/github/v/release/lyamin0/osu-render?color=FF5C9E&label=Скачать)](https://github.com/lyamin0/osu-render/releases/latest)
![Windows x64](https://img.shields.io/badge/Платформа-Windows%20x64-0078D6?logo=windows&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
[![Лицензия MIT](https://img.shields.io/badge/Лицензия-MIT-22C55E.svg)](LICENSE)

### [Скачать последнюю версию](https://github.com/lyamin0/osu-render/releases/latest/download/OsuRender-Setup.exe)

Windows x64 · приложение и FFmpeg уже в установщике · права администратора не нужны

</div>

---

## Скриншоты

<p align="center">
  <img src="docs/assets/gameplay-eden.webp" alt="Предпросмотр геймплея OsuRender" width="100%" />
</p>

<p align="center">
  <img src="docs/assets/launcher-ru.png" alt="Главное окно OsuRender" width="100%" />
</p>

<table>
  <tr>
    <td width="50%"><img src="docs/assets/render-1.png" alt="Кадр из рендера 1" width="100%" /></td>
    <td width="50%"><img src="docs/assets/render-2.png" alt="Кадр из рендера 2" width="100%" /></td>
  </tr>
</table>

<p align="center">
  <img src="docs/assets/render-shorts.png" alt="Вертикальный рендер 9:16 Shorts" width="320" />
</p>

---

## Возможности

- **Экспорт реплеев в видео:** рендер osu!standard `.osr` вместе с картой `.osu` в MP4 — до 4K, до 240 FPS и в отдельном вертикальном режиме 9:16 для TikTok/Shorts с безопасными зонами, широкой игровой полосой, карточкой карты и центрированным HUD.
- **Аппаратное кодирование:** NVIDIA NVENC, AMD AMF и Intel QSV с автоматическим переходом на `libx264`. Доступен Motion Blur 2x/4x/8x.
- **Автопоиск «Лучшего момента» и плавный PP:** поиск самого насыщенного 30-секундного отрезка реплея в один клик, плавный счётчик PP, шкала точности попаданий, график сложности и экран результатов.
- **Отдельное окно предпросмотра:** предпросмотр открывается отдельно, лаунчер остаётся на месте. Звук синхронизирован с игрой; доступны пауза, перемотка стрелками и перетаскивание временной шкалы. Esc или крестик закрывают только предпросмотр.
- **Два стиля хвоста курсора:** аутентичные для osu! затухающие штампы с временным шагом или более длинная и плавная сплошная лента.
- **Скины и игровые эффекты:** ресурсы osu!-скинов, HD-текстуры, цвета комбо, анимация слайдеров, hitsounds, моды и настраиваемый HUD.
- **Очередь и командная строка:** добавляйте несколько реплеев в очередь или запускайте рендер без интерфейса.
- **Интерфейс на русском и английском:** сохранение настроек, выбор скина, поиск osu!-библиотеки, поддержка перетаскивания реплеев и карт.
- **Работа офлайн:** аккаунт и облачные сервисы не нужны. Автоматическую проверку обновлений GitHub можно отключить.

## Установка

1. Скачайте `OsuRender-Setup.exe` со страницы [последнего релиза GitHub](https://github.com/lyamin0/osu-render/releases/latest).
2. Запустите установщик, затем откройте OsuRender через меню «Пуск» или ярлык на рабочем столе.
3. Выберите реплей и карту, проверьте результат в **Предпросмотре** и экспортируйте видео.

Установщик включает .NET 8 и FFmpeg. Уже установленную программу можно обновить через уведомление внутри приложения.

## Управление предпросмотром

| Клавиша или действие | Результат |
| --- | --- |
| `Space` | Пауза / воспроизведение |
| `Влево` / `Вправо` | Перемотка на 5 секунд |
| Перетаскивание нижней шкалы | Переход к выбранному моменту |
| `Esc` или крестик окна | Закрыть предпросмотр и вернуться в лаунчер |

## Рендер из командной строки

```powershell
OsuRender.exe --render `
  --osr "C:\путь\к\реплею.osr" `
  --osu "C:\путь\к\карте.osu" `
  --out "C:\путь\к\видео.mp4" `
  --width 1920 --height 1080 --fps 60 --codec AutoNvenc
```

Дополнительно можно указать `--skin`, `--quality` и `--motion-blur`. Если запустить `OsuRender.exe --render` без обязательных путей, программа выведет полную справку.

## Сборка из исходного кода

Требования: Windows 10/11 x64, .NET 8 SDK и видеокарта с поддержкой OpenGL 3.3. Для сборки установщика также нужен Inno Setup 6.

```powershell
git clone https://github.com/lyamin0/osu-render.git
cd osu-render
.\scripts\download-ffmpeg.ps1
dotnet build OsuRender.sln -c Release
dotnet test OsuRender.sln -c Release
.\scripts\build.ps1
```

Запустите `publish\OsuRender\OsuRender.exe`. Чтобы собрать установщик, установите Inno Setup 6 и выполните `scripts\build-installer.ps1`.

## Ограничения

- Поддерживается только osu!standard; osu!taiko, osu!catch и osu!mania пока не поддерживаются.
- Storyboard и видеофоны карт не рендерятся.
- Режимы cursor-dance и knockout для нескольких реплеев не реализованы.

## Благодарности и лицензия

OsuRender распространяется по [лицензии MIT](LICENSE). Расчёт сложности и performance points основан на [ppy/osu](https://github.com/ppy/osu) (MIT). Список сторонних компонентов и лицензий: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
