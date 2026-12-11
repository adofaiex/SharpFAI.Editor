using ImGui4NET;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Presentation;
using SharpFAI.Player.Engine;
using SharpFAI.Serialization;

namespace SharpFAI.Editor.Widgets;

public sealed unsafe partial class Timeline
{
    private const float CurveModeHeight = 18f;
    private const string CameraCurvePopup = "##camera-curve-context";
    private static readonly EventEnums.Ease[] CameraEases = Enum.GetValues<EventEnums.Ease>()
        .Where(ease => ease is > EventEnums.Ease.Unset and < EventEnums.Ease.INTERNAL_Zero).ToArray();

    private sealed record CurveDrag(CameraCurves.Key Key, EditorDocument Document, ImVec2 Mouse,
        double Low, double High, double UnitsPerPixel, double SecondsPerPixel, object Group)
    {
        public bool? Horizontal { get; set; }
        public EditorDocument.CameraChannelDurationEdit? DurationEdit { get; set; }
    }

    private CurveDrag? _curveDrag;
    private float _curveScroll;
    private bool _scrollingCurves;
    private (JObject Source, CameraCurveChannel Channel)? _selectedCurveKey;
    private (JObject Source, double Time, EventEnums.Ease Ease, bool Target)? _curveContext;
    internal bool CameraCurvesExpanded { get; private set; }
    internal CameraCurves? CurveModel { get; set; }
    internal EditorDocument? CurveDocument { get; set; }
    internal bool CameraCurvesReady { get; set; }
    internal float CurveScale { get; set; } = 1f;
    internal float CurveRowHeight { get; set; } = 40f;
    internal float CurveHeightLimit { get; set; } = float.PositiveInfinity;
    private float ModeHeight => CurveModeHeight * CurveScale;
    internal float PreferredCameraCurveHeight => CameraCurvesExpanded && CurveModel is not null ? ModeHeight + 160 * CurveScale : 0;
    internal float CameraCurveHeight => PreferredCameraCurveHeight == 0 ? 0 : Math.Min(CurveHeightLimit, ModeHeight + 4 * CurveRowHeight);
    internal bool CameraCurveGesture => _curveDrag is not null || _scrollingCurves;
    internal bool CameraCurveContextClick { get; private set; }
    internal JObject? PickedCameraEvent { get; private set; }
    internal double? PickedCameraTrigger { get; private set; }
    internal CameraCurves.Key? StartedCameraDrag { get; private set; }
    internal (double Time, CameraCurveChannel Channel)? AddCameraKey { get; private set; }

    internal void SelectCameraKey(JObject source, CameraCurveChannel channel) => _selectedCurveKey = (source, channel);

    internal void CloseCameraCurves()
    {
        CancelCameraDrag();
        CameraCurvesExpanded = false;
        _selectedCurveKey = null;
        _curveContext = null;
        _curveScroll = 0;
        _scrollingCurves = false;
        CurveModel = null;
    }

    internal bool HandleCameraCurveKeys(bool canDelete)
    {
        var io = ImGui.GetIO();
        if (_curveDrag is not null && (ImGui.IsKeyPressed(ImGuiKey.ImGuiKey_Escape, 0) != 0 ||
            (io->KeyCtrl != 0 || io->KeySuper != 0) && ImGui.IsKeyPressed(ImGuiKey.ImGuiKey_Z, 0) != 0))
        {
            CancelCameraDrag();
            return true;
        }
        if (_selectedCurveKey is not { } key || io->WantTextInput != 0 || ImGui.IsAnyItemActive() != 0)
            return false;
        if (ImGui.IsKeyPressed(ImGuiKey.ImGuiKey_Escape, 0) != 0)
        {
            _selectedCurveKey = null;
            return true;
        }
        if (!canDelete || io->KeyCtrl != 0 || io->KeyAlt != 0 || io->KeySuper != 0 || io->KeyShift != 0 ||
            ImGui.IsKeyPressed(ImGuiKey.ImGuiKey_Delete, 0) == 0) return false;
        DeleteCameraEvent(key.Source);
        return true;
    }

    private void CancelCameraDrag()
    {
        if (_curveDrag is { } drag)
        {
            drag.Document.CancelEditGroup(drag.Group);
            SelectCameraKey(drag.Key.Source, drag.Key.Channel);
        }
        _curveDrag = null;
    }

    private void ResetCameraCurveInput()
    {
        PickedCameraEvent = null;
        PickedCameraTrigger = null;
        StartedCameraDrag = null;
        AddCameraKey = null;
        CameraCurveContextClick = false;
        if (ImGui.IsMouseClicked((int)ImGuiMouseButton.ImGuiMouseButton_Left) != 0)
            _selectedCurveKey = null;
    }

    private void DrawCameraCurveToggle(ImDrawList* draw, float labelEnd, float gutterEnd, float y)
    {
        float radius = 7f * CurveScale;
        var center = WidgetDraw.V2(Math.Min(labelEnd + 6 * CurveScale + radius, gutterEnd - radius - 2),
            y + TrackHeight * .5f);
        var mouse = ImGui.GetMousePos();
        bool hover = ImGui.IsItemHovered() != 0 && mouse.x >= center.x - 11 * CurveScale &&
            mouse.x < gutterEnd && Math.Abs(mouse.y - center.y) < Math.Min(11 * CurveScale, TrackHeight * .5f);
        uint foreground = WidgetDraw.ThemeColor(CameraCurvesReady ? ImGuiCol.ImGuiCol_Text : ImGuiCol.ImGuiCol_TextDisabled);
        ImDrawList.AddCircleFilled(draw, center, radius, WidgetDraw.ThemeColor(
            hover && CameraCurvesReady ? ImGuiCol.ImGuiCol_ButtonHovered : ImGuiCol.ImGuiCol_Button));
        float arm = 3.5f * CurveScale;
        ImDrawList.AddLine(draw, WidgetDraw.V2(center.x - arm, center.y), WidgetDraw.V2(center.x + arm, center.y), foreground, 1.5f);
        if (!CameraCurvesExpanded)
            ImDrawList.AddLine(draw, WidgetDraw.V2(center.x, center.y - arm), WidgetDraw.V2(center.x, center.y + arm), foreground, 1.5f);
        if (!hover) return;
        ImGui.SetTooltip(L.T(!CameraCurvesReady ? "CameraCurveWaiting" : CameraCurvesExpanded ? "CameraCurveCollapse" : "CameraCurveExpand"));
        if (!CameraCurvesReady) return;
        ImGui.SetMouseCursor((int)ImGuiMouseCursor.ImGuiMouseCursor_Hand);
        if (ImGui.IsMouseClicked((int)ImGuiMouseButton.ImGuiMouseButton_Left) == 0) return;
        if (CameraCurvesExpanded) CloseCameraCurves();
        else CameraCurvesExpanded = true;
    }

    private void DrawCameraCurveLabels(ImDrawList* draw, float x, float right, float top)
    {
        if (CurveModel is not { } model) return;
        uint secondary = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_TextDisabled);
        ImDrawList.AddText(draw, WidgetDraw.V2(x + 8, top), secondary, L.T("CameraCurveMode"));
        float rowsTop = top + ModeHeight;
        ImDrawList.PushClipRect(draw, WidgetDraw.V2(x, rowsTop), WidgetDraw.V2(right, top + CameraCurveHeight), 1);
        float scroll = CameraCurveScroll(CameraCurveHeight);
        for (int row = 0; row < model.Tracks.Length; row++)
        {
            var track = model.Tracks[row];
            float y = rowsTop + row * CurveRowHeight - scroll;
            ImDrawList.AddLine(draw, WidgetDraw.V2(x, y), WidgetDraw.V2(right, y), WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Separator), 1f);
            ImDrawList.AddText(draw, WidgetDraw.V2(x + 8, y + 2), CustomThemeColor(track.Label), L.T(track.Label));
            string value = CurveValueLabel(track.Channel, track.At(Playhead));
            ImDrawList.AddText(draw, WidgetDraw.V2(x + 8, y + 2 + ImGui.GetTextLineHeight()), secondary, value);
        }
        ImDrawList.PopClipRect(draw);
    }

    private float CameraCurveScroll(float height) =>
        Math.Clamp(_curveScroll, 0, Math.Max(0, ModeHeight + 4 * CurveRowHeight - height));

    private bool DrawCameraCurves(ImDrawList* draw, ImVec2 origin, float width, float top, float height, bool hovered, bool clicked)
    {
        if (CurveModel is not { } model) return false;
        var mouse = ImGui.GetMousePos();
        float rowsTop = top + ModeHeight;
        float visibleRows = height - ModeHeight;
        float scrollLimit = Math.Max(0, 4 * CurveRowHeight - visibleRows);
        _curveScroll = CameraCurveScroll(height);
        bool inside = hovered && mouse.y >= top && mouse.y < top + height;
        float right = origin.x + width;
        float scrollWidth = 9f * CurveScale;
        bool onScrollbar = scrollLimit > 0 && inside && mouse.y >= rowsTop && mouse.x >= right - scrollWidth;
        _scrollingCurves = scrollLimit > 0 && (_scrollingCurves && ImGui.IsMouseDown(0) != 0 || clicked && onScrollbar);
        if (_scrollingCurves)
            _curveScroll = scrollLimit * Math.Clamp((mouse.y - rowsTop) / Math.Max(1f, visibleRows), 0f, 1f);
        double end = ViewStart + ViewLength;
        double cursorTime = TimeAt(mouse.x, origin.x, width);
        DrawCameraModes(draw, origin.x, width, top, end, inside ? cursorTime : null, model);

        CameraCurves.Key? target = null;
        CameraCurves.Section? segment = null;
        CameraCurves.Section? trigger = null;
        float nearest = 8f * CurveScale;
        (double Low, double High, double Units) targetRange = default;
        uint textColor = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text);
        ImDrawList.PushClipRect(draw, WidgetDraw.V2(origin.x, rowsTop), WidgetDraw.V2(right, top + height), 1);
        for (int row = 0; row < model.Tracks.Length; row++)
        {
            var track = model.Tracks[row];
            float y = rowsTop + row * CurveRowHeight - _curveScroll;
            if (y >= top + height) break;
            float bottom = y + CurveRowHeight;
            if (bottom <= rowsTop) continue;
            bool onRow = inside && !onScrollbar && mouse.y >= rowsTop && mouse.y >= y && mouse.y < bottom;
            ImDrawList.AddRectFilled(draw, WidgetDraw.V2(origin.x, y), WidgetDraw.V2(origin.x + width, bottom),
                WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_FrameBg, .28f));
            ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, y), WidgetDraw.V2(origin.x + width, y),
                WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Separator, .8f), 1f);

            var (low, high) = _curveDrag is { } drag && drag.Key.Channel == track.Channel
                ? (drag.Low, drag.High) : CurveRange(track, end);
            float padding = Math.Min(5f * CurveScale, CurveRowHeight * .2f);
            float plotHeight = Math.Max(1f, CurveRowHeight - 2 * padding);
            float ValueY(float value) => bottom - padding -
                (float)Math.Clamp(float.IsNaN(value) ? 0 : (value - low) / (high - low), -1, 2) * plotHeight;
            ImVec2 Point(double time, float value) => WidgetDraw.V2(XAt(time, origin.x, width), ValueY(value));
            uint color = CustomThemeColor(track.Label);
            // Start immediately before the first visible section to include a jump at the left edge.
            int first = Math.Max(0, track.SectionAt(Math.BitDecrement(ViewStart)));
            ImDrawList.PushClipRect(draw, WidgetDraw.V2(origin.x, y), WidgetDraw.V2(origin.x + width, bottom), 1);
            for (int index = first; index < track.Sections.Length; index++)
            {
                var section = track.Sections[index];
                if (section.Start > end) break;
                double start = Math.Max(ViewStart, section.Start);
                double stop = Math.Min(end, index + 1 < track.Sections.Length ? track.Sections[index + 1].Start : end);
                double motionEnd = Math.Clamp(section.Value.Channel.Timing.Start + section.Value.Channel.Timing.Duration, start, stop);
                var point = Point(start, section.Value.At(start));
                int steps = Math.Max(1, (int)Math.Ceiling((XAt(motionEnd, origin.x, width) - point.x) * .5f));
                for (int step = 1; step <= steps; step++)
                {
                    double time = start + (motionEnd - start) * step / steps;
                    var next = Point(time, section.Value.At(time));
                    ImDrawList.AddLine(draw, point, next, color, 1.5f);
                    point = next;
                }
                if (motionEnd < stop)
                    ImDrawList.AddLine(draw, point, Point(stop, section.Value.At(stop)), color, 1.5f);
                if (index > 0 && start == section.Start)
                {
                    var before = Point(start, track.Sections[index - 1].Value.At(start));
                    var after = Point(start, section.Value.From);
                    if (!section.Break) ImDrawList.AddLine(draw, before, Point(start, section.Value.At(start)), color, 1f);
                    if (section.Source is not null)
                    {
                        float radius = 3.5f * CurveScale;
                        DrawCurveDiamond(draw, after, radius, color);
                        if (onRow && Distance(after, mouse) < 6 * CurveScale) trigger = section;
                    }
                }
            }
            for (int index = FirstCurveKey(track.Keys, ViewStart); index < track.Keys.Length && track.Keys[index].End <= end; index++)
            {
                var key = track.Keys[index];
                var point = Point(key.End, key.PlotValue);
                float radius = 4f * CurveScale;
                if (key.Truncated) ImDrawList.AddCircle(draw, point, radius, color, 12, 1.5f);
                else ImDrawList.AddCircleFilled(draw, point, radius, color);
                if (_selectedCurveKey is { } selected && ReferenceEquals(selected.Source, key.Source) && selected.Channel == key.Channel)
                    ImDrawList.AddCircle(draw, point, radius + 2f, textColor, 14, 1.25f);
                float distance = Distance(point, mouse);
                if (!onRow || distance >= nearest) continue;
                nearest = distance;
                target = key;
                targetRange = (low, high, (high - low) / plotHeight);
            }
            if (onRow)
            {
                var current = track.Sections[track.SectionAt(cursorTime)];
                var cursor = Point(cursorTime, current.Value.At(cursorTime));
                if (Math.Abs(cursor.y - mouse.y) < 8 * CurveScale) segment = current;
                if (_curveDrag is null)
                {
                    uint guide = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_TextDisabled, .6f);
                    ImDrawList.AddLine(draw, WidgetDraw.V2(cursor.x, y), WidgetDraw.V2(cursor.x, bottom), guide, 1f);
                    ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, cursor.y), WidgetDraw.V2(origin.x + width, cursor.y), guide, 1f);
                    if (target is null && ImGui.IsMouseDown(0) == 0)
                    {
                        var owner = trigger ?? segment;
                        string description = owner?.Source is { } source
                            ? "\n" + L.F("CameraCurveSegmentHint", EditorDocument.Floor(source), owner.Value.Value.Channel.Timing.Ease)
                            : "";
                        ImGui.SetTooltip($"{FormatPosition(cursorTime)} · {CurveValueLabel(track.Channel, current.Value.At(cursorTime))}{description}");
                    }
                }
            }
            ImDrawList.PopClipRect(draw);
        }
        float positionBottom = Math.Min(top + height, rowsTop + CurveRowHeight * 2 - _curveScroll);
        for (int index = Math.Max(1, model.ModeAt(Math.BitDecrement(ViewStart)) + 1); index < model.Modes.Length; index++)
        {
            double time = model.Modes[index].Start;
            if (time < ViewStart) continue;
            if (time > end) break;
            float x = XAt(time, origin.x, width);
            uint color = WidgetDraw.WithAlpha(CustomThemeColor("TimelineCameraEvents"), .65f);
            for (float y = rowsTop; y < positionBottom; y += 6)
                ImDrawList.AddLine(draw, WidgetDraw.V2(x, y), WidgetDraw.V2(x, Math.Min(y + 3, positionBottom)), color, 1f);
        }
        ImDrawList.PopClipRect(draw);
        if (scrollLimit > 0)
        {
            float thumb = visibleRows * visibleRows / (4 * CurveRowHeight);
            float y = rowsTop + (visibleRows - thumb) * _curveScroll / scrollLimit;
            ImDrawList.AddRectFilled(draw, WidgetDraw.V2(right - scrollWidth, rowsTop), WidgetDraw.V2(right, top + height),
                WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_ScrollbarBg));
            ImDrawList.AddRectFilled(draw, WidgetDraw.V2(right - scrollWidth, y), WidgetDraw.V2(right, y + thumb),
                WidgetDraw.ThemeColor(onScrollbar ? ImGuiCol.ImGuiCol_ScrollbarGrabHovered : ImGuiCol.ImGuiCol_ScrollbarGrab), 3f);
            if (_scrollingCurves) return true;
        }
        if (target is { } keyHit && _curveDrag is null)
        {
            ImGui.SetMouseCursor((int)ImGuiMouseCursor.ImGuiMouseCursor_Hand);
            ImGui.SetTooltip(L.F("CameraCurveKeyHint", FormatPosition(keyHit.End), EditorDocument.Floor(keyHit.Source),
                CurveValueLabel(keyHit.Channel, keyHit.AuthoredValue), keyHit.Timing.Ease, keyHit.Timing.Duration / keyHit.SecondsPerBeat) +
                (keyHit.Truncated ? "\n" + L.T("CameraCurveInterrupted") : "") +
                "\n" + L.T("CameraCurveDragHint"));
        }
        if (inside && ImGui.IsMouseClicked((int)ImGuiMouseButton.ImGuiMouseButton_Right) != 0 &&
            (target?.Source ?? trigger?.Source ?? segment?.Source) is { } context)
        {
            var timing = target?.Timing ?? (trigger ?? segment)?.Value.Channel.Timing ?? default;
            _curveContext = (context, timing.Start, timing.Ease, target.HasValue);
            CameraCurveContextClick = true;
            ImGui.OpenPopup(CameraCurvePopup, 0);
        }
        if (_curveDrag is not null)
        {
            UpdateCameraDrag(mouse);
            return true;
        }
        if (!clicked || !inside) return false;
        if (target is { } picked)
        {
            SelectCameraKey(picked.Source, picked.Channel);
            PickedCameraEvent = picked.Source;
            if (CameraCurvesReady && CurveDocument is { } document)
                _curveDrag = new(picked, document, mouse, targetRange.Low, targetRange.High,
                    targetRange.Units, ViewLength / width, new object());
            return true;
        }
        PickedCameraEvent = trigger?.Source;
        PickedCameraTrigger = trigger?.Start;
        if (trigger is not null) return true;
        int channelRow = (int)Math.Floor((mouse.y - rowsTop + _curveScroll) / CurveRowHeight);
        if (CameraCurvesReady && mouse.y >= rowsTop && (uint)channelRow < (uint)model.Tracks.Length &&
            ImGui.IsMouseDoubleClicked((int)ImGuiMouseButton.ImGuiMouseButton_Left) != 0)
        {
            AddCameraKey = (cursorTime, model.Tracks[channelRow].Channel);
            return true;
        }
        return false;
    }

    private void DrawCameraModes(ImDrawList* draw, float left, float width, float top, double end,
        double? hoverTime, CameraCurves model)
    {
        for (int index = model.ModeAt(ViewStart); index < model.Modes.Length; index++)
        {
            var mode = model.Modes[index];
            double stop = index + 1 < model.Modes.Length ? model.Modes[index + 1].Start : end;
            if (mode.Start >= end) break;
            if (stop <= ViewStart) continue;
            float x = XAt(Math.Max(mode.Start, ViewStart), left, width);
            float right = XAt(Math.Min(stop, end), left, width);
            var bottom = top + ModeHeight;
            uint color = CustomThemeColor("TimelineCameraEvents");
            ImDrawList.AddRectFilled(draw, WidgetDraw.V2(x, top), WidgetDraw.V2(right, bottom),
                WidgetDraw.WithAlpha(color, index % 2 == 0 ? .19f : .31f));
            string name = L.T("Option_CamMovementType_" + mode.Mode);
            if (right - x > ImGui.CalcTextSize(name).x + 8)
                ImDrawList.AddText(draw, WidgetDraw.V2(x + 4, top), color, name);
            if (hoverTime >= Math.Max(mode.Start, ViewStart) && hoverTime < stop && ImGui.GetMousePos().y < bottom)
                ImGui.SetTooltip(name);
        }
        string? hint = model.HasRepeats ? L.T("CameraCurveRepeats") : model.Tracks.All(track => track.Keys.Length == 0)
            ? L.T("CameraCurveEmpty") : null;
        if (hint is not null && ImGui.CalcTextSize(hint).x < width * .7f)
            ImDrawList.AddText(draw, WidgetDraw.V2(left + width - ImGui.CalcTextSize(hint).x - 6, top),
                WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_TextDisabled), hint);
    }

    private (double Low, double High) CurveRange(CameraCurves.Track track, double end)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int index = Math.Max(0, track.SectionAt(Math.BitDecrement(ViewStart)));
            index < track.Sections.Length && track.Sections[index].Start <= end; index++)
        {
            var section = track.Sections[index];
            double start = Math.Max(ViewStart, section.Start);
            double stop = Math.Min(end, index + 1 < track.Sections.Length ? track.Sections[index + 1].Start : end);
            double motionEnd = Math.Clamp(section.Value.Channel.Timing.Start + section.Value.Channel.Timing.Duration, start, stop);
            for (int sample = 0; sample <= 12; sample++)
                Include(section.Value.At(start + (motionEnd - start) * sample / 12));
        }
        for (int index = FirstCurveKey(track.Keys, ViewStart); index < track.Keys.Length && track.Keys[index].End <= end; index++)
            Include(track.Keys[index].PlotValue);
        if (!double.IsFinite(low)) low = high = 0;
        double pad = Math.Max((high - low) * .1, track.Channel == CameraCurveChannel.Zoom ? 5 : .5);
        return (low - pad, high + pad);

        void Include(float value)
        {
            if (!float.IsFinite(value)) return;
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }
    }

    private static int FirstCurveKey(CameraCurves.Key[] keys, double time)
    {
        int first = 0, last = keys.Length;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (keys[middle].End < time) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    private static float Distance(ImVec2 a, ImVec2 b) =>
        MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));

    private static void DrawCurveDiamond(ImDrawList* draw, ImVec2 point, float radius, uint color)
    {
        var top = WidgetDraw.V2(point.x, point.y - radius);
        var right = WidgetDraw.V2(point.x + radius, point.y);
        var bottom = WidgetDraw.V2(point.x, point.y + radius);
        var left = WidgetDraw.V2(point.x - radius, point.y);
        ImDrawList.AddLine(draw, top, right, color, 1f);
        ImDrawList.AddLine(draw, right, bottom, color, 1f);
        ImDrawList.AddLine(draw, bottom, left, color, 1f);
        ImDrawList.AddLine(draw, left, top, color, 1f);
    }

    private static string CurveValueLabel(CameraCurveChannel channel, float value) => channel switch
    {
        CameraCurveChannel.X or CameraCurveChannel.Y => L.F("CameraCurveTiles", value),
        CameraCurveChannel.Rotation => $"{value:0.##}°",
        _ => $"{value:0.##}%",
    };

    private void UpdateCameraDrag(ImVec2 mouse)
    {
        if (_curveDrag is not { } drag) return;
        if (ImGui.IsMouseDown(0) == 0)
        {
            _curveDrag = null;
            return;
        }
        float dx = mouse.x - drag.Mouse.x, dy = drag.Mouse.y - mouse.y;
        if (drag.Horizontal is null)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < 4 * CurveScale) return;
            drag.Horizontal = Math.Abs(dx) > Math.Abs(dy);
            StartedCameraDrag = drag.Key;
        }
        var key = drag.Key;
        var io = ImGui.GetIO();
        double scale = io->KeyAlt != 0 ? .1 : 1;
        if (drag.Horizontal == true)
        {
            double beats = Math.Max(0, (key.Timing.Duration + dx * drag.SecondsPerPixel * scale) / key.SecondsPerBeat);
            if (io->KeyShift != 0) beats = Math.Round(beats);
            if (Math.Abs(beats - key.Timing.Duration / key.SecondsPerBeat) < 1e-6)
            {
                drag.Document.CancelEditGroup(drag.Group);
                SelectCameraKey(key.Source, key.Channel);
            }
            else if (float.IsFinite((float)beats))
            {
                if (drag.DurationEdit is null)
                {
                    drag.DurationEdit = PrepareCameraDurationEdit(drag.Document, key);
                    if (drag.DurationEdit is { } created) PickedCameraEvent = created.Channel;
                }
                if (drag.DurationEdit is { } edit)
                {
                    drag.Document.SetCameraChannelDuration(edit, beats, drag.Group);
                    SelectCameraKey(edit.Channel, key.Channel);
                }
                else
                    drag.Document.SetEnabledEventField(key.Source, "duration", new JValue(beats), drag.Group);
            }
            return;
        }
        double value = key.AuthoredValue + dy * drag.UnitsPerPixel * scale;
        if (io->KeyShift != 0) value = Math.Round(value);
        if (key.Channel == CameraCurveChannel.Zoom) value = Math.Max(0, value);
        if (Math.Abs(value - key.AuthoredValue) < 1e-6)
            drag.Document.CancelEditGroup(drag.Group);
        else
            WriteCameraCurveValue(drag.Document, key.Source, key.Channel, value, drag.Group);
    }

    internal static EditorDocument.CameraChannelDurationEdit? PrepareCameraDurationEdit(EditorDocument document,
        CameraCurves.Key key)
    {
        var settings = LevelPlaybackSettings.Read(document.Settings);
        bool relative = key.Mode is EventEnums.CamMovementType.LastPosition or EventEnums.CamMovementType.LastPositionNoRotation;
        bool authoredMode = key.Source["relativeTo"] is JValue { Type: JTokenType.String } &&
            key.Source["disabled"]?["relativeTo"] is not JValue { Value: true };
        if (!authoredMode && !HasOtherCameraChannels(key.Source, key.Channel)) return null;
        bool legacySource = settings.LegacyCameraRelativeTo && !authoredMode;
        string field = key.Channel switch
        {
            CameraCurveChannel.X or CameraCurveChannel.Y => "position",
            CameraCurveChannel.Rotation => "rotation",
            _ => "zoom",
        };
        int? axis = key.Channel is CameraCurveChannel.X or CameraCurveChannel.Y
            ? key.Channel == CameraCurveChannel.X ? 0 : 1 : null;
        double neutral = key.StartValue;
        double target = key.PlotValue;
        if (axis.HasValue)
        {
            if (relative || legacySource) neutral = 0;
            if (relative || settings.LegacyCameraRelativeTo) target = key.PlotValue - key.StartValue;
        }
        else if (key.Channel == CameraCurveChannel.Rotation && key.Mode == EventEnums.CamMovementType.LastPosition)
        {
            if (!legacySource) neutral = 0;
            if (!settings.LegacyCameraRelativeTo) target -= key.StartValue;
        }
        return document.PrepareCameraChannelDurationEdit(key.Source, field, axis, neutral, target);
    }

    private static bool HasOtherCameraChannels(JObject source, CameraCurveChannel selected)
    {
        var disabled = source["disabled"] as JObject;
        if (disabled?["position"] is not JValue { Value: true } && source["position"] is JArray position)
        {
            if (selected != CameraCurveChannel.X && position.ElementAtOrDefault(0) is JValue { Type: JTokenType.Float or JTokenType.Integer })
                return true;
            if (selected != CameraCurveChannel.Y && position.ElementAtOrDefault(1) is JValue { Type: JTokenType.Float or JTokenType.Integer })
                return true;
        }
        return selected != CameraCurveChannel.Rotation && disabled?["rotation"] is not JValue { Value: true } &&
                source["rotation"] is JValue { Type: JTokenType.Float or JTokenType.Integer } ||
            selected != CameraCurveChannel.Zoom && disabled?["zoom"] is not JValue { Value: true } &&
                source["zoom"] is JValue { Type: JTokenType.Float or JTokenType.Integer };
    }

    private static void WriteCameraCurveValue(EditorDocument document, JObject source, CameraCurveChannel channel,
        double value, object group)
    {
        if (!float.IsFinite((float)value)) return;
        if (channel is CameraCurveChannel.X or CameraCurveChannel.Y)
        {
            int axis = channel == CameraCurveChannel.X ? 0 : 1;
            if (source["position"] is not JArray position || axis >= position.Count) return;
            var updated = (JArray)position.DeepClone();
            updated[axis] = value;
            document.Set(source, "position", updated, group);
        }
        else
            document.Set(source, channel == CameraCurveChannel.Rotation ? "rotation" : "zoom", new JValue(value), group);
    }

    internal void DrawCameraCurveContext()
    {
        if (ImGui.BeginPopup(CameraCurvePopup, 0) == 0) return;
        if (_curveContext is not { } context || CurveDocument is not { } document ||
            !document.ActionTokens.Any(item => ReferenceEquals(item, context.Source)))
            ImGui.CloseCurrentPopup();
        else
        {
            if (ImGui.MenuItem(L.T("CameraCurveLocate")) != 0)
            {
                PickedCameraEvent = context.Source;
                PickedCameraTrigger = context.Time;
            }
            if (context.Target && ImGui.MenuItem(L.T("CameraCurveDelete")) != 0) DeleteCameraEvent(context.Source);
            if (ImGui.BeginMenu(L.T("CameraCurveEase")) != 0)
            {
                foreach (var ease in CameraEases)
                    if (ImGui.MenuItem(ease.ToString(), null, (byte)(ease == context.Ease ? 1 : 0)) != 0)
                        document.SetEnabledEventField(context.Source, "ease", new JValue(ease.ToString()), null);
                ImGui.EndMenu();
            }
        }
        ImGui.EndPopup();
    }

    private void DeleteCameraEvent(JObject source)
    {
        if (CurveDocument is { } document && document.ActionTokens.Any(item => ReferenceEquals(item, source)))
            document.Remove(source);
        _selectedCurveKey = null;
    }
}
