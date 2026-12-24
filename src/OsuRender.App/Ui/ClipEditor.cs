using OsuRender.Core.Audio;
using System.Numerics;
using ImGuiNET;
using OsuRender.App.Preview;
using Silk.NET.Input;
using static OsuRender.App.Preview.ClipTimeline;
using static OsuRender.App.Ui.UiTheme;

namespace OsuRender.App.Ui;

internal enum EditorAction { None, Apply, Cancel }

internal sealed class ClipEditor
{
    private enum Drag { None, Seek, Start, End }

    private readonly PreviewPlayer _player;
    public PreviewPlayer Player => _player;
    private readonly float[] _density;
    private readonly double[] _misses;
    private Drag _drag;
    private double _dragOffset;
    private bool _resume;
    private bool _loop;

    public ClipTimeline Range { get; }

    public ClipEditor(PreviewPlayer player, ClipTimeline range, (float[] Density, double[] Misses) graph)
    {
        _player = player;
        Range = range;
        (_density, _misses) = graph;
        _player.SeekSeconds(range.Start);
    }

    private void Play()
    {
        double now = _player.CurrentRealSeconds;
        double start = Range.PositionForPlay(now);
        if (start != now) _player.SeekSeconds(start);
        _player.Play();
    }

    private EditTimeline? _preview;
    public bool Previewing => _preview != null;
    public float Gain { get; private set; } = 1;

    public void PreviewOutput(bool fade)
    {
        if (_preview != null) { StopOutput(); return; }
        PauseAt(0);
        _preview = new EditTimeline(Range.Duration, Selected.Count > 0
            ? ShortsFinder.Merge(Selected) : [new Cut(Range.Start, Range.Length)], fade);
        _player.SetEdit(_preview);
        _player.Play();
    }

    public void StopOutput()
    {
        if (_preview == null) return;
        _player.Pause();
        var point = _preview.At(Math.Min(_player.CurrentRealSeconds, _preview.Duration), Range.FrameStep);
        _player.SetEdit(null);
        _preview = null;
        Gain = 1;
        _player.SeekSeconds(point.Source);
    }

    public Moment[] Suggestions { get; set; } = [];
    public List<Cut> Selected { get; } = new();
    public void Focus(Cut cut)
    {
        Range.Reset();
        Range.SetStart(cut.Start);
        Range.SetEnd(cut.Start + cut.Duration);
        PauseAt(cut.Start);
    }

    private void PauseAt(double time)
    {
        StopOutput();
        if (_player.IsPlaying) _player.Pause();
        _player.SeekSeconds(time);
    }

    public void HandleKey(Key key)
    {
        if (_drag != Drag.None) return;
        if (_preview != null && key == Key.Space) { _player.TogglePause(); return; }
        StopOutput();
        double now = _player.CurrentRealSeconds;
        switch (key)
        {
            case Key.Space:
                if (_player.IsPlaying) _player.Pause();
                else Play();
                break;
            case Key.Left:
            case Key.Right:
                double target = now + (key == Key.Left ? -5 : 5);
                if (target < Range.Start || target >= Range.End) PauseAt(target);
                else _player.SeekSeconds(target);
                break;
            case Key.Comma: PauseAt(now - Range.FrameStep); break;
            case Key.Period: PauseAt(now + Range.FrameStep); break;
            case Key.I: Range.SetStart(now); break;
            case Key.O:
                Range.SetEnd(now);
                PauseAt(Range.End);
                break;
            case Key.L: _loop = !_loop; break;
        }
    }

    public double Tick()
    {
        // Reading the playhead can itself pause WASAPI at the end of the audio.
        bool wasPlaying = _player.IsPlaying;
        double now = _player.CurrentRealSeconds;
        if (_preview != null)
        {
            if (now >= _preview.Duration)
            {
                if (!_loop) { StopOutput(); return _player.CurrentRealSeconds; }
                _player.SeekSeconds(now = 0);
                if (!_player.IsPlaying) _player.Play();
            }
            var point = _preview.At(now, Range.FrameStep);
            Gain = point.Gain;
            return point.Source;
        }
        if (!wasPlaying || now < Range.End) return now;
        if (!_loop)
        {
            PauseAt(Range.End);
            return Range.End;
        }
        _player.SeekSeconds(Range.Start);
        if (!_player.IsPlaying) _player.Play();
        return Range.Start;
    }

    private static float ScaleFor(Vector2 size) =>
        MathF.Min(Scale, MathF.Min(size.X / 740f, size.Y / 340f));

    public static float PanelHeight(Vector2 size) => MathF.Ceiling(152f * ScaleFor(size));

    public EditorAction Draw(double now)
    {
        var size = ImGui.GetIO().DisplaySize;
        float s = ScaleFor(size);
        float h = PanelHeight(size);
        ImGui.SetNextWindowPos(new Vector2(0, size.Y - h));
        ImGui.SetNextWindowSize(new Vector2(size.X, h));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(7, 0) * s);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(5, 3) * s);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, BgSidebar);
        ImGui.Begin("##ClipEditor", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav);
        ImGui.SetWindowFontScale(s / Scale);
        var origin = ImGui.GetWindowPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddLine(origin, origin + new Vector2(size.X, 0), Col32(BorderSubtle));
        float pad = 18 * s;
        float width = size.X - 2 * pad;
        DrawTrack(dl, origin + new Vector2(pad, 35 * s), width, s, now);

        var header = origin + new Vector2(pad, 9 * s);
        string clock = $"{FormatTime(now)} / {FormatTime(Range.Duration)}";
        dl.AddText(header, Col32(AccentCyan), clock);
        string caption = Range.IsTrimmed
            ? $"{FormatTime(Range.Start)}  -  {FormatTime(Range.End)}    |    {FormatTime(Range.Length)}"
            : L10n.ClipFull;
        float left = ImGui.CalcTextSize(clock).X;
        float right = width - ImGui.CalcTextSize(caption).X;
        dl.AddText(header + new Vector2(right, 0), Col32(Range.IsTrimmed ? AccentPink : TextSecondary), caption);
        float hintWidth = ImGui.CalcTextSize(L10n.ClipKeys).X;
        if (right - left > hintWidth + 32 * s)
            dl.AddText(header + new Vector2((left + right - hintWidth) / 2, 0), Col32(TextMuted), L10n.ClipKeys);

        ImGui.SetCursorPos(new Vector2(pad, 108 * s));
        Vector2 ButtonSize(float w) => new Vector2(w, 33) * s;
        if (SecondaryButton(_player.IsPlaying ? L10n.PreviewPause : L10n.PreviewPlay, ButtonSize(86)))
            HandleKey(Key.Space);
        ImGui.SameLine();
        if (Button(L10n.ClipStart, ButtonSize(76))) HandleKey(Key.I);
        ImGui.SameLine();
        if (Button(L10n.ClipEnd, ButtonSize(76))) HandleKey(Key.O);
        ImGui.SameLine();
        if (ChipButton(L10n.ClipLoop, _loop, 114 * s / Scale, 33 * s / Scale)) HandleKey(Key.L);
        ImGui.SameLine();
        if (Button(L10n.ClipReset, ButtonSize(82))) { StopOutput(); Range.Reset(); Selected.Clear(); }

        var action = EditorAction.None;
        ImGui.SameLine(size.X - pad - 214 * s);
        if (Button(L10n.ClipCancel, ButtonSize(87))) action = EditorAction.Cancel;
        ImGui.SameLine();
        if (PrimaryButton(L10n.ClipApply, ButtonSize(120))) action = EditorAction.Apply;
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(4);
        return action;
    }

    private void DrawTrack(ImDrawListPtr dl, Vector2 p, float w, float s, double now)
    {
        float X(double t) => p.X + w * (float)(t / Range.Duration);
        float top = p.Y + 21 * s;
        float bottom = p.Y + 62 * s;
        float grip = 8 * s;

        ImGui.SetCursorScreenPos(p - new Vector2(grip, 0));
        ImGui.InvisibleButton("##Timeline", new Vector2(w + grip * 2, 66 * s));
        Vector2 mouse = ImGui.GetMousePos();
        bool hovered = ImGui.IsItemHovered();
        double time = Math.Clamp((mouse.X - p.X) / w, 0, 1) * Range.Duration;
        float d1 = Math.Abs(mouse.X - (X(Range.Start) - grip * 0.5f));
        float d2 = Math.Abs(mouse.X - (X(Range.End) + grip * 0.5f));
        var hit = mouse.Y < top || Math.Min(d1, d2) > grip + 2 * s
            ? Drag.Seek : d1 <= d2 ? Drag.Start : Drag.End;
        if (ImGui.IsItemActivated())
        {
            StopOutput();
            _drag = hit;
            _dragOffset = hit == Drag.Seek ? 0 : (hit == Drag.Start ? Range.Start : Range.End) - time;
            _resume = _player.IsPlaying;
            if (_resume) _player.Pause();
        }
        if (_drag != Drag.None)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                double boundary = mouse.X <= p.X ? 0 : mouse.X >= p.X + w ? Range.Duration : time + _dragOffset;
                if (_drag == Drag.Start) Range.SetStart(boundary);
                if (_drag == Drag.End) Range.SetEnd(boundary);
                now = _drag == Drag.Start ? Range.Start : _drag == Drag.End ? Range.End : time;
                _player.SeekSeconds(now);
            }
            else
            {
                if (_resume && _drag == Drag.Seek && now >= Range.Start && now < Range.End)
                    Play();
                _drag = Drag.None;
            }
        }
        if (hovered || _drag != Drag.None)
        {
            var target = _drag == Drag.None ? hit : _drag;
            ImGui.SetMouseCursor(target == Drag.Seek ? ImGuiMouseCursor.Hand : ImGuiMouseCursor.ResizeEW);
            ImGui.BeginTooltip();
            ImGui.TextColored(AccentCyan, FormatTime(_drag == Drag.None ? time : now));
            if (_drag == Drag.None)
            {
                ImGui.PushTextWrapPos(390 * s);
                ImGui.TextWrapped(L10n.ClipHint);
                ImGui.PopTextWrapPos();
            }
            ImGui.EndTooltip();
        }

        int marks = Math.Clamp((int)(w / (125 * s)), 2, 16);
        for (int i = 0; i <= marks; i++)
        {
            double t = Range.Duration * i / marks;
            string label = $"{(int)t / 60}:{(int)t % 60:00}";
            float x = Math.Clamp(X(t) - ImGui.CalcTextSize(label).X / 2, p.X, p.X + w - ImGui.CalcTextSize(label).X);
            dl.AddText(new Vector2(x, p.Y), Col32(TextMuted), label);
        }

        float a = X(Range.Start), b = X(Range.End);
        dl.AddRectFilled(new Vector2(p.X, top), new Vector2(p.X + w, bottom), Col32(BgInput), 5 * s);
        dl.AddRectFilled(new Vector2(a, top), new Vector2(b, bottom), Col32(AccentPink with { W = 0.14f }));
        float bar = w / _density.Length;
        for (int i = 0; i < _density.Length; i++)
        {
            float x = p.X + bar * i;
            float y = bottom - (3 + 30 * _density[i]) * s;
            uint color = Col32(x + bar < a || x > b ? Hex(0x48536A) : AccentCyan with { W = 0.74f });
            dl.AddRectFilled(new Vector2(x, y), new Vector2(x + bar - Math.Min(bar * 0.16f, s), bottom), color);
        }
        foreach (var m in Suggestions)
            dl.AddRectFilled(new(X(m.Cut.Start), bottom - (2 + 3 * (int)m.Kind) * s),
                new(X(m.Cut.Start + m.Cut.Duration), bottom - 3 * (int)m.Kind * s), Col32(AccentCyan));
        foreach (var cut in Selected)
            dl.AddRectFilled(new(X(cut.Start), top), new(X(cut.Start + cut.Duration), top + 4 * s), Col32(AccentPink));
        foreach (double miss in _misses)
            dl.AddCircleFilled(new Vector2(X(miss), top + 5 * s), 3 * s, Col32(AccentRed));

        uint pink = Col32(AccentPink);
        dl.AddRect(new Vector2(a, top), new Vector2(b, bottom), pink, 2 * s, ImDrawFlags.None, 2 * s);
        void DrawGrip(float x, float side)
        {
            float center = x + side * grip * 0.5f;
            dl.AddRectFilled(new Vector2(center - grip, top), new Vector2(center + grip, bottom), pink, 4 * s);
            dl.AddLine(new Vector2(center, top + 13 * s), new Vector2(center, bottom - 13 * s), Col32(BgWindow), 2 * s);
        }
        DrawGrip(a, -1);
        DrawGrip(b, 1);
        float head = X(now);
        dl.AddLine(new Vector2(head, top - 3 * s), new Vector2(head, bottom + 3 * s), Col32(TextPrimary), 2 * s);
        dl.AddTriangleFilled(new Vector2(head - 5 * s, top - 3 * s), new Vector2(head + 5 * s, top - 3 * s),
            new Vector2(head, top + 4 * s), Col32(TextPrimary));
    }
}
