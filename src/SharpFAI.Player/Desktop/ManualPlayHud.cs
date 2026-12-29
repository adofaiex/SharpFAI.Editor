using ImGui4NET;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Play;

namespace SharpFAI.Player;

public static unsafe class ManualPlayHud
{
    private static readonly string[] HitTextKeys = Enum.GetValues<HitMargin>().Select(m => "HitText_" + m).ToArray();
    private static readonly (HitMargin Margin, float Left, float Right)[] MeterBands =
    [
        (HitMargin.TooEarly, -1.05f, -1),
        (HitMargin.VeryEarly, -1, -.75f),
        (HitMargin.EarlyPerfect, -.75f, -.5f),
        (HitMargin.Perfect, -.5f, .5f),
        (HitMargin.LatePerfect, .5f, .75f),
        (HitMargin.VeryLate, .75f, 1),
        (HitMargin.TooLate, 1, 1.05f),
    ];

    public static void Draw(LevelRenderer renderer)
    {
        ImGuiViewport* viewport = ImGui.GetMainViewport();
        ImVec2 end = new() { x = viewport->WorkPos.x + viewport->WorkSize.x, y = viewport->WorkPos.y + viewport->WorkSize.y };
        Draw(renderer, ImGui.GetForegroundDrawList(viewport), viewport->Pos, end, null, viewport->Pos,
            new ImVec2 { x = viewport->Pos.x + viewport->Size.x, y = viewport->Pos.y + viewport->Size.y });
    }

    public static void Draw(LevelRenderer renderer, ImDrawList* draw, ImVec2 min, ImVec2 max,
        Func<string, string>? localize = null, ImVec2? imageMin = null, ImVec2? imageMax = null)
    {
        PlaySession session = renderer.PlaySession;
        if (!renderer.ManualPlayEnabled || renderer.IsLoading || !session.IsTracking)
            return;

        DrawHitTexts(renderer, draw, imageMin ?? min, imageMax ?? max, localize);
        DrawErrorMeter(draw, min, max, session.ErrorMeter, renderer.ErrorMeterTime, session.Stats, localize);

        ImVec2 center = new()
        {
            x = (min.x + max.x) * .5f,
            y = (min.y + max.y) * .5f,
        };
        if (session.Failed)
        {
            string prompt = session.CheckpointFloor > 0
                ? string.Format(localize?.Invoke("HudRetryCheckpoint") ?? "按任意键从 #{0:N0} 重试", session.CheckpointFloor)
                : localize?.Invoke("HudRetry") ?? "按任意键重新开始";
            DrawCentered(draw, center, prompt, ImGui.GetFontSize() * 1.5f, renderer.CurrentDefaultText);
        }
        else if (renderer.IsPlaying && session.Countdown is int remaining)
        {
            DrawCentered(draw, center, remaining == 0 ? "GO!" : remaining.ToString(), ImGui.GetFontSize() * 4f, renderer.CurrentDefaultText);
        }
    }

    private static void DrawHitTexts(LevelRenderer renderer, ImDrawList* draw, ImVec2 min, ImVec2 max,
        Func<string, string>? localize)
    {
        float width = max.x - min.x, height = max.y - min.y;
        if (width <= 0 || height <= 0) return;
        var projection = renderer.HitTextProjection;
        double now = renderer.ErrorMeterTime;
        var texts = renderer.PlaySession.HitTexts;
        texts.Expire(now);
        float unit = renderer.RenderedCamera.Zoom * height / renderer.Camera.ViewportHeight;
        float baseSize = Math.Clamp(50 * unit, 14, 64);
        for (int i = 0; i < texts.Count; i++)
        {
            var hit = texts[i];
            uint alpha = (uint)(hit.OpacityAt(now) * 255);
            if (alpha == 0) continue;
            var clip = projection.Row0 * hit.Position.X + projection.Row1 * hit.Position.Y + projection.Row3;
            if (clip.W <= 0) continue;
            ImVec2 center = new()
            {
                x = min.x + (1 + clip.X / clip.W) * width * .5f,
                y = min.y + (1 - clip.Y / clip.W) * height * .5f,
            };
            float size = baseSize * hit.ScaleAt(now);
            uint rgb = hit.Margin switch
            {
                HitMargin.EarlyPerfect or HitMargin.LatePerfect => 0x4EFFA0,
                HitMargin.VeryEarly or HitMargin.VeryLate => 0x4E6FFF,
                HitMargin.TooEarly or HitMargin.TooLate => 0x0000FF,
                _ => 0xFF58D9,
            };
            DrawCentered(draw, center, localize?.Invoke(HitTextKeys[(int)hit.Margin]) ?? ChineseHitText(hit.Margin),
                size, tint: rgb | (alpha << 24));
        }
    }

    internal static string ChineseHitText(HitMargin margin) => margin switch
    {
        HitMargin.EarlyPerfect => "稍快！",
        HitMargin.LatePerfect => "稍慢！",
        HitMargin.VeryEarly => "太快！",
        HitMargin.VeryLate => "太慢！",
        HitMargin.TooEarly => "太快！！",
        HitMargin.TooLate => "太慢！！",
        HitMargin.Miss => "失误……",
        HitMargin.Overload => "按太快……",
        _ => string.Empty,
    };

    private static void DrawErrorMeter(ImDrawList* draw, ImVec2 min, ImVec2 max, HitErrorMeter meter, double time,
        HitStats stats, Func<string, string>? localize)
    {
        const float referenceWidth = 2560;
        const float halfWidth = 150;
        float width = max.x - min.x, height = max.y - min.y;
        if (width <= 0 || height <= 0) return;
        float scale = Math.Min(width / referenceWidth, height / 680f);
        float center = (min.x + max.x) * .5f;
        string[] counts = MeterBands.Select(band => stats[band.Margin].ToString("N0")).ToArray();
        float[] widths = counts.Select(text => ImGui.CalcTextSize(text).x).ToArray();
        float requiredUnit = 0;
        for (int i = 1; i < MeterBands.Length; i++)
        {
            float spacing = (MeterBands[i].Left + MeterBands[i].Right -
                MeterBands[i - 1].Left - MeterBands[i - 1].Right) * .5f;
            requiredUnit = Math.Max(requiredUnit, ((widths[i - 1] + widths[i]) * .5f + 6) / spacing);
        }
        float unit = Math.Min(Math.Max(halfWidth * scale, requiredUnit), Math.Max(1, (width - 32) / 2.3f));
        float textScale = Math.Min(1, unit / Math.Max(1, requiredUnit));
        float fontSize = ImGui.GetFontSize() * textScale;
        float rowHeight = fontSize + 5;
        float y = max.y - Math.Max(80f * scale, 19f * scale + 3 * rowHeight + 12);
        float barHalfHeight = 6f * scale;

        ImDrawList.AddRectFilled(draw, Point(center - 1.08f * unit, y - 10f * scale),
            Point(center + 1.08f * unit, y + 10f * scale), 0xED221F21, 4f * scale, 0);

        foreach (var band in MeterBands) Band(band.Left, band.Right, band.Margin);

        ImDrawList.AddLine(draw, Point(center, y - barHalfHeight), Point(center, y + barHalfHeight),
            0xBFFFFFFF, Math.Max(1, 2f * scale));
        for (int i = 0; i < meter.Count; i++)
        {
            var tick = meter[i];
            uint alpha = (uint)(tick.OpacityAt(time) * 255);
            if (alpha == 0) continue;
            float x = center + tick.Offset * unit;
            ImDrawList.AddLine(draw, Point(x, y - 19f * scale), Point(x, y - 3f * scale),
                (MeterColor(tick.Margin) & 0x00FFFFFF) | (alpha << 24), Math.Max(1f, 3f * scale));
        }

        float hand = center + meter.HandAt(time) * unit;
        ImDrawList.AddTriangleFilled(draw, Point(hand, y + 9f * scale),
            Point(hand - 7f * scale, y + 19f * scale), Point(hand + 7f * scale, y + 19f * scale), 0xFFFCF8F5);

        float textY = y + 19f * scale + 5;
        for (int i = 0; i < MeterBands.Length; i++)
        {
            var band = MeterBands[i];
            float x = center + (band.Left + band.Right) * .5f * unit;
            CounterAt(x, textY, band.Margin);
        }
        textY += rowHeight;
        CounterAt(center - unit, textY, HitMargin.Overload);
        CounterAt(center, textY, HitMargin.Auto);
        CounterAt(center + unit, textY, HitMargin.Miss);
        string summary = string.Format(localize?.Invoke("HudSummary") ?? "总计 {0:N0}   {1:P2}", stats.Total, stats.Accuracy);
        TextAt(center, textY + rowHeight, summary, 0xFFFFFFFF);

        string Label(HitMargin margin) => localize?.Invoke("Hud_" + margin) ?? HitJudge.Label(margin);
        void CounterAt(float x, float top, HitMargin margin)
        {
            string text = stats[margin].ToString("N0");
            TextAt(x, top, text, margin == HitMargin.Auto ? 0xFFDED7CD : MeterColor(margin));
            float half = ImGui.CalcTextSize(text).x * textScale * .5f;
            if (ImGui.IsMouseHoveringRect(Point(x - half, top), Point(x + half, top + fontSize), 1) != 0)
                ImGui.SetTooltip(Label(margin));
        }
        void TextAt(float x, float top, string text, uint color)
        {
            float textWidth = ImGui.CalcTextSize(text).x * textScale;
            ImVec2 position = Point(Math.Clamp(x - textWidth * .5f, min.x + 4, Math.Max(min.x + 4, max.x - textWidth - 4)), top);
            ImDrawList.AddText(draw, ImGui.GetFont(), fontSize, in position, color, text, null, 0f);
        }

        void Band(float left, float right, HitMargin margin) => ImDrawList.AddRectFilled(draw,
            Point(center + left * unit, y - barHalfHeight), Point(center + right * unit, y + barHalfHeight),
            MeterColor(margin), 0, 0);

        static ImVec2 Point(float x, float y) => new() { x = x, y = y };
    }

    private static uint MeterColor(HitMargin margin) => margin switch
    {
        HitMargin.Perfect => 0xFF7EE15D,
        HitMargin.EarlyPerfect or HitMargin.LatePerfect => 0xFF6EE3F1,
        HitMargin.VeryEarly or HitMargin.VeryLate => 0xFF6A8BF4,
        _ => 0xFF5656F3,
    };

    private static void DrawCentered(ImDrawList* draw, ImVec2 center, string text, float fontSize,
        DefaultTextTimeline.State? style = null, uint? tint = null)
    {
        ImFont* font = ImGui.GetFont();
        ImVec2 size = ImGui.CalcTextSize(text, null, 0, -1f);
        float scale = fontSize / ImGui.GetFontSize();
        ImVec2 position = new() { x = center.x - size.x * scale * .5f, y = center.y - size.y * scale * .5f };
        ImVec2 shadow = new() { x = position.x + 2f, y = position.y + 2f };
        uint shadowColor = style is { } s ? Color(s.Shadow) : (tint & 0xFF000000) ?? 0xE0000000;
        uint textColor = style is { } t ? Color(t.Color) : tint ?? 0xFFFFFFFF;
        ImDrawList.AddText(draw, font, fontSize, in shadow, shadowColor, text, null, 0f);
        ImDrawList.AddText(draw, font, fontSize, in position, textColor, text, null, 0f);

        static uint Color(OpenTK.Mathematics.Vector4 color) => ImGui.GetColorU32(new ImVec4
        { x = color.X, y = color.Y, z = color.Z, w = color.W });
    }
}
