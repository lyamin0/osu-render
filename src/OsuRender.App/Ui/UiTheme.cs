using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;

namespace OsuRender.App.Ui;

public sealed record UiFonts(ImFontPtr Regular, ImFontPtr Heading, ImFontPtr Title);

public static class UiTheme
{
    // Layered dark palette (osu!lazer / modern desktop dark)
    public static readonly Vector4 BgWindow = Hex(0x0F1117);
    public static readonly Vector4 BgSidebar = Hex(0x151822);
    public static readonly Vector4 BgCard = Hex(0x1B1F2C);
    public static readonly Vector4 BgCardHover = Hex(0x222839);
    public static readonly Vector4 BgInput = Hex(0x23293A);
    public static readonly Vector4 BgInputHover = Hex(0x2C344A);
    public static readonly Vector4 BorderSubtle = Hex(0x2B3246);

    public static readonly Vector4 TextPrimary = Hex(0xF0F2F8);
    public static readonly Vector4 TextSecondary = Hex(0x9BA3B8);
    public static readonly Vector4 TextMuted = Hex(0x636C85);

    public static readonly Vector4 AccentPink = Hex(0xFF5C9E);
    public static readonly Vector4 AccentPinkHover = Hex(0xFF75AE);
    public static readonly Vector4 AccentPinkActive = Hex(0xE04484);

    public static readonly Vector4 AccentCyan = Hex(0x4FC3FF);
    public static readonly Vector4 AccentCyanHover = Hex(0x70D0FF);
    public static readonly Vector4 AccentGreen = Hex(0x4ADE80);
    public static readonly Vector4 AccentOrange = Hex(0xFB923C);
    public static readonly Vector4 AccentRed = Hex(0xF87171);

    public static Vector4 Hex(uint rgb, float alpha = 1f) => new(
        ((rgb >> 16) & 0xFF) / 255f,
        ((rgb >> 8) & 0xFF) / 255f,
        (rgb & 0xFF) / 255f,
        alpha);

    public static uint Col32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    public static void EnableWindowsDarkTitleBar(nint hwnd)
    {
        if (hwnd == 0) return;
        try
        {
            int useDark = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win11 / Win10 20H1+), fallback 19
            if (DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
        }
        catch { }
    }

    public static void ApplyModernDarkTheme()
    {
        var style = ImGui.GetStyle();
        var colors = style.Colors;

        // Geometry (4/8px grid)
        style.WindowRounding = 0f;
        style.ChildRounding = 10f;
        style.FrameRounding = 6f;
        style.PopupRounding = 10f;
        style.ScrollbarRounding = 8f;
        style.GrabRounding = 6f;
        style.TabRounding = 6f;

        style.WindowBorderSize = 0f;
        style.ChildBorderSize = 1f;
        style.PopupBorderSize = 1f;
        style.FrameBorderSize = 0f;

        style.WindowPadding = new Vector2(16, 16);
        style.FramePadding = new Vector2(12, 7);
        style.ItemSpacing = new Vector2(10, 10);
        style.ItemInnerSpacing = new Vector2(8, 6);
        style.ScrollbarSize = 10f;
        style.GrabMinSize = 14f;

        colors[(int)ImGuiCol.Text] = TextPrimary;
        colors[(int)ImGuiCol.TextDisabled] = TextMuted;
        colors[(int)ImGuiCol.WindowBg] = BgWindow;
        colors[(int)ImGuiCol.ChildBg] = BgCard;
        colors[(int)ImGuiCol.PopupBg] = Hex(0x181C28, 0.98f);
        colors[(int)ImGuiCol.Border] = BorderSubtle;
        colors[(int)ImGuiCol.BorderShadow] = Vector4.Zero;

        colors[(int)ImGuiCol.FrameBg] = BgInput;
        colors[(int)ImGuiCol.FrameBgHovered] = BgInputHover;
        colors[(int)ImGuiCol.FrameBgActive] = Hex(0x343D57);

        colors[(int)ImGuiCol.TitleBg] = BgSidebar;
        colors[(int)ImGuiCol.TitleBgActive] = BgSidebar;
        colors[(int)ImGuiCol.TitleBgCollapsed] = BgSidebar;

        colors[(int)ImGuiCol.ScrollbarBg] = Hex(0x12151E, 0.4f);
        colors[(int)ImGuiCol.ScrollbarGrab] = Hex(0x343B52);
        colors[(int)ImGuiCol.ScrollbarGrabHovered] = Hex(0x47506E);
        colors[(int)ImGuiCol.ScrollbarGrabActive] = AccentPink;

        colors[(int)ImGuiCol.CheckMark] = AccentPink;
        colors[(int)ImGuiCol.SliderGrab] = AccentPink;
        colors[(int)ImGuiCol.SliderGrabActive] = AccentPinkHover;

        colors[(int)ImGuiCol.Button] = BgInput;
        colors[(int)ImGuiCol.ButtonHovered] = BgInputHover;
        colors[(int)ImGuiCol.ButtonActive] = Hex(0x363F5A);

        colors[(int)ImGuiCol.Header] = AccentPink with { W = 0.22f };
        colors[(int)ImGuiCol.HeaderHovered] = AccentPink with { W = 0.34f };
        colors[(int)ImGuiCol.HeaderActive] = AccentPink with { W = 0.48f };

        colors[(int)ImGuiCol.Separator] = BorderSubtle;
        colors[(int)ImGuiCol.SeparatorHovered] = AccentPink;
        colors[(int)ImGuiCol.SeparatorActive] = AccentPink;

        colors[(int)ImGuiCol.PlotHistogram] = AccentPink;
        colors[(int)ImGuiCol.PlotHistogramHovered] = AccentPinkHover;

        colors[(int)ImGuiCol.ModalWindowDimBg] = new Vector4(0.03f, 0.04f, 0.06f, 0.72f);
    }

    public static bool PrimaryButton(string label, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, AccentPink);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentPinkHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentPinkActive);
        ImGui.PushStyleColor(ImGuiCol.Text, Vector4.One);
        bool clicked = ImGui.Button(label, size);
        ImGui.PopStyleColor(4);
        return clicked;
    }

    public static bool SecondaryButton(string label, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, AccentCyan with { W = 0.20f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentCyan with { W = 0.34f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentCyan with { W = 0.48f });
        ImGui.PushStyleColor(ImGuiCol.Text, AccentCyanHover);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.Border, AccentCyan with { W = 0.45f });
        bool clicked = ImGui.Button(label, size);
        ImGui.PopStyleColor(5);
        ImGui.PopStyleVar();
        return clicked;
    }

    public static bool ChipButton(string label, bool selected, float width = 0f)
    {
        if (selected)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, AccentPink with { W = 0.28f });
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentPink with { W = 0.38f });
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentPink with { W = 0.48f });
            ImGui.PushStyleColor(ImGuiCol.Text, Vector4.One);
            ImGui.PushStyleColor(ImGuiCol.Border, AccentPink);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, BgInput);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, BgInputHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Hex(0x343D57));
            ImGui.PushStyleColor(ImGuiCol.Text, TextSecondary);
            ImGui.PushStyleColor(ImGuiCol.Border, BorderSubtle);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        }

        bool clicked = ImGui.Button(label, new Vector2(width, 32f));
        ImGui.PopStyleColor(5);
        ImGui.PopStyleVar();
        return clicked;
    }

    public static bool NavItem(string label, bool active, float height = 42f)
    {
        var cursorPos = ImGui.GetCursorScreenPos();
        float availW = ImGui.GetContentRegionAvail().X;

        ImGui.PushStyleColor(ImGuiCol.Button, active ? AccentPink with { W = 0.16f } : Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, active ? AccentPink with { W = 0.22f } : BgCardHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentPink with { W = 0.30f });
        ImGui.PushStyleColor(ImGuiCol.Text, active ? TextPrimary : TextSecondary);
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new Vector2(0.08f, 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);

        bool clicked = ImGui.Button(label, new Vector2(availW, height));

        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(4);

        if (active)
        {
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(
                new Vector2(cursorPos.X, cursorPos.Y + 8f),
                new Vector2(cursorPos.X + 3.5f, cursorPos.Y + height - 8f),
                Col32(AccentPink), 2f);
        }

        return clicked;
    }

    public static void DrawBadge(string text, Vector4 bg, Vector4 fg)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var textSz = ImGui.CalcTextSize(text);
        var pad = new Vector2(8, 3);
        var size = textSz + pad * 2;
        dl.AddRectFilled(pos, pos + size, Col32(bg), 5f);
        dl.AddText(pos + pad, Col32(fg), text);
        ImGui.Dummy(size);
    }

    public static void Text(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public static void BeginCard(string id, Vector2 size, float padding = 16f)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding, padding));
        ImGui.BeginChild(id, size, ImGuiChildFlags.Border | ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
    }

    public static void BeginScrollCard(string id, Vector2 size, float padding = 14f)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding, padding));
        ImGui.BeginChild(id, size, ImGuiChildFlags.Border | ImGuiChildFlags.AlwaysUseWindowPadding);
    }

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    public static void SectionTitle(string text, UiFonts? fonts)
    {
        if (fonts != null) ImGui.PushFont(fonts.Heading);
        Text(TextPrimary, text);
        if (fonts != null) ImGui.PopFont();
        ImGui.Spacing();
    }
}
