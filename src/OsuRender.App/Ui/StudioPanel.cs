using System.Numerics;
using System.Text.Json;
using System.Windows.Forms;
using ImGuiNET;
using OsuRender.App.Preview;
using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Replays;
using OsuRender.Core.Settings;
using OsuRender.Core.Simulation;

namespace OsuRender.App.Ui;

internal sealed class StudioPanel(AppSettings settings, ClipEditor editor, Beatmap map, Replay replay,
    SimulationResult sim, MixedAudio audio, double lastFrame)
{
    private int tab, seconds = 15;
    private int analyzedSeconds;
    private bool grid = true, snap = true, dragging;
    private string selected = "LivePp", message = "";
    private Vector2 mouseStart, original;
    private Vector4 rect;
    private readonly Dictionary<string, Vector4> bounds = new();
    private bool Portrait => settings.VideoHeight > settings.VideoWidth;
    private static string T(string en, string ru) => L10n.IsRussian ? ru : en;
    private static readonly string[] Names = ["LivePp", "Accuracy", "Combo", "KeyOverlay", "HitCounters",
        "HitError", "PlayerName", "HpBar", "ProgressBar", "Score", "Mods", "StrainGraph"];
    private static readonly string[] Labels = ["PP", "ACC", "Комбо", "Клавиши", "Счётчики", "Точность по времени",
        "Игрок и карта", "HP", "Прогресс", "Счёт", "Моды", "Сложность"];

    public const float Header = 42;
    public float Draw(Vector2 display)
    {
        const ImGuiWindowFlags fixedWindow = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new(display.X, Header));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 6));
        ImGui.Begin("##Tools", fixedWindow | ImGuiWindowFlags.NoScrollbar);
        ImGui.SetWindowFontScale(1 / UiTheme.Scale);
        void Tab(int id, string label)
        {
            if (id > 0) ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Button, tab == id ? new Vector4(.58f,.18f,.39f,1) : UiTheme.BgInput);
            if (ImGui.Button(label, new(94, 29))) { tab = id; dragging = false; }
            ImGui.PopStyleColor();
        }
        Tab(0, T("Trim","Обрезка"));
        Tab(1, "HUD");
        Tab(2, "Shorts");
        Tab(3, T("Results","Сверка"));
        ImGui.SameLine();
        bool fade = settings.FadeEdges;
        if (ImGui.Checkbox(T("Fade 3s","Затухание 3 с"), ref fade)) { editor.StopOutput(); settings.FadeEdges = fade; }
        ImGui.SameLine();
        if (ImGui.Button(editor.Previewing ? T("Stop","Стоп") : T("Play edit","Смотреть итог"), new(130, 29)))
            editor.PreviewOutput(settings.FadeEdges);
        ImGui.SameLine();
        AudioControls();
        if (editor.Selected.Count > 0 && display.X > 1080)
        {
            ImGui.SameLine();
            ImGui.TextColored(UiTheme.AccentPink, Summary());
        }
        ImGui.End();
        ImGui.PopStyleVar();
        settings.Hud.Bounds = tab == 1 ? bounds : null;
        if (tab != 2) editor.Suggestions = [];
        if (tab != 2) analyzedSeconds = 0;
        if (tab == 0) return 0;
        float width = Math.Min(296, display.X * .44f);
        ImGui.SetNextWindowPos(new(display.X - width, Header));
        ImGui.SetNextWindowSize(new(width, Math.Max(1, display.Y - ClipEditor.PanelHeight(display) - Header)));
        ImGui.Begin("##Studio", fixedWindow);
        ImGui.SetWindowFontScale(1 / UiTheme.Scale);
        if (tab == 1) Hud();
        if (tab == 2) Shorts();
        if (tab == 3) Results();
        ImGui.End();
        return width;
    }

    private float lastVolume = 1;
    private (int Id, string Name)[] outputs = [];

    private void AudioControls()
    {
        var player = editor.Player;
        string label = player.AudioError != null ? T("Audio !", "Звук !") :
            $"{T("Audio", "Звук")} {(int)Math.Round(player.Volume * 100)}%";
        if (ImGui.Button(label + "###AudioButton", new(108, 29)))
        {
            outputs = PreviewPlayer.Devices().ToArray();
            ImGui.OpenPopup("##audioSettings");
        }
        var a = ImGui.GetItemRectMin();
        var b = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddRectFilled(new(a.X, b.Y - 3),
            new(a.X + (b.X - a.X) * Math.Min(1, player.Peak), b.Y),
            ImGui.ColorConvertFloat4ToU32(UiTheme.AccentCyan));
        ImGui.SetNextWindowSize(new(330, 0), ImGuiCond.Always);
        if (!ImGui.BeginPopup("##audioSettings")) return;
        ImGui.TextColored(UiTheme.AccentCyan, T("Preview volume", "Громкость предпросмотра"));
        int volume = (int)Math.Round(player.Volume * 100);
        ImGui.SetNextItemWidth(165);
        if (ImGui.SliderInt("##Volume", ref volume, 0, 100, "%d%%")) player.Volume = volume / 100f;
        ImGui.SameLine();
        if (ImGui.Button(volume == 0 ? T("Unmute", "Включить") : T("Mute", "Выключить")))
        {
            if (volume > 0) { lastVolume = player.Volume; player.Volume = 0; }
            else player.Volume = lastVolume;
        }
        ImGui.Separator();
        ImGui.TextUnformatted(T("Output device", "Устройство вывода"));
        string system = T("Windows default", "По умолчанию");
        if (ImGui.Selectable(system + " · WaveOut", player.Device == -1 && player.Backend == "WaveOut"))
            player.SwitchOutput(-1);
        foreach (var device in outputs)
            if (ImGui.Selectable($"{device.Name}##out{device.Id}", player.Device == device.Id))
                player.SwitchOutput(device.Id);
        if (ImGui.Selectable(system + " · WASAPI", player.Backend == "WASAPI"))
            player.SwitchOutput(-1, true);
        if (player.AudioError != null) ImGui.TextWrapped(player.AudioError);
        ImGui.TextWrapped(T("If the meter moves but you hear nothing, check OsuRender in Windows Volume Mixer.",
            "Если индикатор движется, а звука нет, проверь громкость OsuRender в микшере Windows."));
        ImGui.EndPopup();
    }

    private string Summary()
    {
        var cuts = ShortsFinder.Merge(editor.Selected);
        return $"Shorts   {cuts.Length}   /   {ClipTimeline.FormatTime(cuts.Sum(c => c.Duration))}";
    }

    private void Shorts()
    {
        ImGui.TextColored(UiTheme.AccentCyan, T("Seconds per clip", "Секунд на фрагмент"));
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##Seconds", ref seconds, 3, 60) || analyzedSeconds != seconds)
        {
            analyzedSeconds = seconds;
            editor.Suggestions = ShortsFinder.Find(map, sim, audio, lastFrame, seconds);
        }
        ImGui.TextWrapped(T("Click to preview. Tick to include.", "Нажми для просмотра. Отметь для монтажа."));
        string[] labels = L10n.IsRussian ? ["Джампы", "Стрим", "Прирост PP", "Мисс", "Без сброса", "Финал"] :
            ["Jumps", "Stream", "PP gain", "Miss", "Combo", "Choke"];
        foreach (var m in editor.Suggestions)
        {
            var c = m.Cut;
            bool check = editor.Selected.Contains(c);
            if (ImGui.Checkbox($"##pick{m.Kind}", ref check))
            {
                editor.StopOutput();
                if (check) editor.Selected.Add(c);
                else editor.Selected.Remove(c);
            }
            ImGui.SameLine();
            if (ImGui.Button($"{labels[(int)m.Kind]}   {ClipTimeline.FormatTime(c.Start)}##{m.Kind}", new(-1, 25)))
                editor.Focus(c);
        }
        ImGui.Separator();
        if (ImGui.Button(T("+ Current range", "+ Текущий отрезок"), new(-1, 26)))
        {
            editor.StopOutput();
            Cut cut = new(editor.Range.Start, editor.Range.Length);
            if (!editor.Selected.Contains(cut)) editor.Selected.Add(cut);
        }
        if (editor.Selected.Count == 0) return;
        ImGui.TextColored(UiTheme.AccentPink, Summary());
        ImGui.TextWrapped(T("Only checked clips export. Overlaps merge.", "В экспорт идут выбранные отрезки. Пересечения объединяются."));
        if (ImGui.Button(T("Clear montage", "Очистить монтаж"))) { editor.StopOutput(); editor.Selected.Clear(); }
        for (int i = 0; i < editor.Selected.Count; i++)
        {
            var c = editor.Selected[i];
            if (ImGui.SmallButton($"x##remove{i}")) { editor.StopOutput(); editor.Selected.RemoveAt(i); break; }
            ImGui.SameLine();
            if (ImGui.Selectable($"{ClipTimeline.FormatTime(c.Start)}   +{c.Duration:0.##} s##cut{i}")) editor.Focus(c);
        }
    }

    private void Results()
    {
        ImGui.TextColored(UiTheme.AccentCyan, T("Replay vs simulation", "Реплей и симуляция"));
        if (!ImGui.BeginTable("##results", 3, ImGuiTableFlags.RowBg)) return;
        ImGui.TableSetupColumn("");
        ImGui.TableSetupColumn(".osr");
        ImGui.TableSetupColumn(T("Sim", "Расчёт"));
        ImGui.TableHeadersRow();
        void Row(string name, long file, long computed)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(name);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(file.ToString());
            ImGui.TableNextColumn(); ImGui.TextColored(file == computed ? UiTheme.AccentCyan : UiTheme.AccentPink, computed.ToString());
        }
        Row("300", replay.Count300, sim.Count300);
        Row("100", replay.Count100, sim.Count100);
        Row("50", replay.Count50, sim.Count50);
        Row("Miss", replay.CountMiss, sim.CountMiss);
        Row("Combo", replay.MaxCombo, sim.MaxCombo);
        Row("Score", replay.TotalScore, sim.TotalScore);
        ImGui.EndTable();
        ImGui.TextWrapped(T("Differences are marked in pink.", "Расхождения выделены розовым."));
    }

    private HudStyle Current()
    {
        var layout = settings.Hud.For(Portrait);
        if (!layout.TryGetValue(selected, out var style)) layout[selected] = style = new();
        return style;
    }

    private void Hud()
    {
        ImGui.TextColored(UiTheme.AccentCyan, Portrait ? "HUD   /   9:16" : "HUD   /   16:9");
        if (!settings.ShowHud) ImGui.TextWrapped(T("Enable HUD in settings", "Включи HUD в настройках"));
        ImGui.Checkbox(T("Grid","Сетка"), ref grid);
        ImGui.SameLine();
        ImGui.Checkbox(T("Snap","Привязка"), ref snap);
        int index = Array.IndexOf(Names, selected);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##Widget", ref index, L10n.IsRussian ? Labels : Names, Portrait ? 9 : Names.Length))
            selected = Names[index];
        var style = Current();
        float Slider(string label, float value, float min, float max)
        {
            ImGui.SetNextItemWidth(-88);
            ImGui.SliderFloat(label, ref value, min, max, "%.2f");
            return value;
        }
        style.X = Slider("X", style.X, -1, 1);
        style.Y = Slider("Y", style.Y, -1, 1);
        style.Scale = Slider(T("Scale","Размер"), style.Scale, .25f, 3);
        style.Alpha = Slider(T("Opacity","Альфа"), style.Alpha, 0, 1);
        Vector3 color = new(style.R, style.G, style.B);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##Tint", ref color)) (style.R, style.G, style.B) = (color.X, color.Y, color.Z);
        int font = style.Font;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##Font", ref font, HudStyle.Fonts, HudStyle.Fonts.Length)) style.Font = font;
        bool shadow = style.Shadow;
        if (ImGui.Checkbox(T("Text shadow","Тень текста"), ref shadow)) style.Shadow = shadow;
        ImGui.SameLine();
        if (ImGui.Button(T("Reset","Сброс"))) settings.Hud.For(Portrait).Remove(selected);
        ImGui.Separator();
        ImGui.TextUnformatted(T("Presets / JSON", "Пресеты / JSON"));
        if (ImGui.Button(T("Save","Сохранить"))) Preset(true);
        ImGui.SameLine();
        if (ImGui.Button(T("Load","Загрузить"))) Preset(false);
        if (message.Length > 0) ImGui.TextWrapped(message);
    }

    private void Preset(bool save)
    {
        try
        {
            string dir = Path.Combine(AppSettings.AppDataDirectory, "HUD");
            Directory.CreateDirectory(dir);
            using FileDialog dlg = save ? new SaveFileDialog { DefaultExt = "json" } : new OpenFileDialog();
            dlg.InitialDirectory = dir;
            dlg.Filter = "HUD (*.json)|*.json";
            if (dlg.ShowDialog() != DialogResult.OK) return;
            if (save) File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(settings.Hud, new JsonSerializerOptions { WriteIndented = true }));
            else
            {
                string json = File.ReadAllText(dlg.FileName);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("Landscape", out _) && !doc.RootElement.TryGetProperty("Portrait", out _))
                    throw new JsonException(T("Invalid HUD preset","Неверный пресет HUD"));
                settings.Hud = HudLayout.Parse(json);
            }
            message = Path.GetFileName(dlg.FileName);
        }
        catch (Exception ex) { message = ex.Message; }
    }

    public void Overlay(Vector2 origin, Vector2 size, Vector2 pixels)
    {
        if (editor.Gain < 1)
            ImGui.GetForegroundDrawList().AddRectFilled(origin, origin + size,
                ImGui.ColorConvertFloat4ToU32(new(0, 0, 0, 1 - editor.Gain)));
        if (tab != 1 || editor.Previewing) return;
        var dl = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        dl.PushClipRect(origin, origin + size);
        if (grid)
            for (int i = 1; i < 10; i++)
            {
                var x = origin + new Vector2(size.X * i / 10, 0);
                var y = origin + new Vector2(0, size.Y * i / 10);
                uint col = i == 5 ? 0x66ffffffu : 0x26ffffffu;
                dl.AddLine(x, x + new Vector2(0, size.Y), col);
                dl.AddLine(y, y + new Vector2(size.X, 0), col);
            }
        bool inside = ImGui.IsMouseHoveringRect(origin, origin + size, false) && !ImGui.GetIO().WantCaptureMouse;
        string? hover = null;
        Vector4 hovered = default;
        float area = float.MaxValue;
        foreach (var (key, r) in bounds)
        {
            var a = origin + new Vector2(r.X, r.Y) * size / pixels;
            var b = origin + new Vector2(r.Z, r.W) * size / pixels;
            if (key == selected) dl.AddRect(a, b, ImGui.ColorConvertFloat4ToU32(UiTheme.AccentPink), 2, ImDrawFlags.None, 2);
            float next = (b.X - a.X) * (b.Y - a.Y);
            if (inside && next < area && ImGui.IsMouseHoveringRect(a - new Vector2(3), b + new Vector2(3), false))
            {
                area = next;
                hover = key;
                hovered = new(a.X, a.Y, b.X, b.Y);
            }
        }
        if (hover != null && !dragging)
        {
            dl.AddRect(new(hovered.X, hovered.Y), new(hovered.Z, hovered.W), 0xffffffff);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                selected = hover;
                var style = Current();
                original = new(style.X, style.Y);
                mouseStart = mouse;
                rect = hovered;
                dragging = true;
            }
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) dragging = false;
        if (dragging || hover != null) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        if (dragging)
        {
            var delta = mouse - mouseStart;
            float Align(float d, float lo, float hi, float start, float length)
            {
                if (snap)
                {
                    if (Math.Abs(lo + d - start) < 7) d = start - lo;
                    else if (Math.Abs(hi + d - start - length) < 7) d = start + length - hi;
                    else if (grid)
                    {
                        float center = (lo + hi) / 2 - start;
                        float shift = MathF.Round((center + d) * 10 / length) * length / 10 - center - d;
                        if (Math.Abs(shift) < 5) d += shift;
                    }
                }
                return Math.Clamp(d, start - hi + 3, start + length - lo - 3);
            }
            var style = Current();
            style.X = Math.Clamp(original.X + Align(delta.X, rect.X, rect.Z, origin.X, size.X) / size.X, -1, 1);
            style.Y = Math.Clamp(original.Y + Align(delta.Y, rect.Y, rect.W, origin.Y, size.Y) / size.Y, -1, 1);
        }
        dl.PopClipRect();
    }
}
