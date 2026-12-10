using System.Globalization;
using ImGui4NET;
using OpenTK.Mathematics;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;
using SharpFAI.Player;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor.Widgets;

/// <summary>
/// A single clip on the timeline.
/// </summary>
public sealed class TimelineClip
{
    public TimelineClip(string label, double start, double duration, Vector4 color)
    {
        Label = label;
        Start = start;
        Duration = duration;
        Color = color;
    }

    public string Label { get; set; }

    /// <summary>Start time in seconds.</summary>
    public double Start { get; set; }

    /// <summary>Duration in seconds.</summary>
    public double Duration { get; set; }

    public Vector4 Color { get; set; }

    /// <summary>Track index this clip belongs to.</summary>
    public int Track { get; set; }

    public object? UserData { get; set; }
}

/// <summary>
/// Zoomable, pannable timeline with ticks, tracks and clips, including drag and snapping.
/// </summary>
public sealed unsafe partial class Timeline
{
    public ApplicationThemeRuntime? Theme { get; set; }
    private uint CustomThemeColor(string id)
    {
        if (Theme is { } theme) return theme.Packed(id);
        var color = ApplicationThemeColors.Custom(ApplicationSettings.EditorDefaults.Theme, id);
        return ImGui.ColorConvertFloat4ToU32(in color);
    }

    internal const double MinimumViewLength = .005;
    internal float TimeRulerHeight { get; set; } = 20f;
    internal float WaveformHeight { get; set; }
    internal float TimeSignatureHeight { get; set; }
    private float TimeSignatureBandOffset => TimeRulerHeight + WaveformHeight;
    private float BeatBandOffset => TimeSignatureBandOffset + TimeSignatureHeight;
    private static readonly double[] TickSteps =
        [.001, .002, .005, .01, .02, .05, .1, .25, .5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600];
    private readonly List<TimelineClip> _clips = [];
    private readonly Dictionary<TimelineClip, (double Start, double GrabOffset)> _drag = [];
    private double? _rangeDragStart;
    private bool _rangeDragMoved;
    private bool _floorRangeGesture;
    internal PlaybackRange? PlaybackRange { get; set; }
    private bool SelectingPlaybackRange => _rangeDragStart.HasValue;
    internal double? RangeDragTarget { get; private set; }
    internal bool RangeClearedBySeek { get; private set; }
    internal bool HoveringPlaybackRange { get; private set; }
    internal double? PickedTimeSignatureBeat { get; private set; }

    /// <summary>Whether clips were modified last frame.</summary>
    public bool ClipsModified { get; private set; }

    /// <summary>Left edge of the visible range, in seconds.</summary>
    public double ViewStart { get; set; }

    /// <summary>Length of the visible range, in seconds.</summary>
    public double ViewLength { get; set; } = 10.0;

    /// <summary>Number of tracks.</summary>
    public int TrackCount { get; set; } = 3;

    /// <summary>Height of each track row.</summary>
    public float TrackHeight { get; set; } = 26f;

    /// <summary>Height of the ruler band.</summary>
    public float RulerHeight { get; set; } = 20f;

    /// <summary>Snap interval while dragging; 0 disables snapping.</summary>
    public double SnapInterval { get; set; } = 0.25;

    /// <summary>Playhead position in seconds.</summary>
    public double Playhead { get; set; }

    /// <summary>Whether the wheel zooms the view.</summary>
    public bool AllowZoom { get; set; } = true;

    /// <summary>The clip selected by the user.</summary>
    public TimelineClip? Selected { get; private set; }

    public IReadOnlyList<TimelineClip> Clips => _clips;

    public void Add(TimelineClip clip)
    {
        _clips.Add(clip);
    }

    public bool Remove(TimelineClip clip) => _clips.Remove(clip);

    public void Clear()
    {
        _clips.Clear();
        _drag.Clear();
        Selected = null;
    }

    /// <summary>Fit the view around every clip.</summary>
    public void FitToClips(double padding = 0.1)
    {
        if (_clips.Count == 0)
        {
            return;
        }

        double min = double.MaxValue;
        double max = double.MinValue;
        foreach (TimelineClip clip in _clips)
        {
            min = Math.Min(min, clip.Start);
            max = Math.Max(max, clip.Start + clip.Duration);
        }

        double span = Math.Max(max - min, 0.001);
        ViewStart = min - span * padding;
        ViewLength = span * (1.0 + padding * 2.0);
    }

    /// <summary>
    /// Draw the timeline. Returns true when the playhead moved this frame.
    /// </summary>
    public bool Draw(string id) => Draw(id, null, null, null, [], [], -1, null, false, true, false, double.NaN, null, out _, out _);

    internal bool DrawChart(string id, double duration, EditorBeatClock clock, EditorTimeSignatures signatures,
        ReadOnlySpan<double> floorTimes, ReadOnlySpan<TimelineEventTrack> eventTracks, int selectedFloor, int? rangeAnchor, bool editing, bool canSeek,
        bool playing, double previousPlayhead, TimelineFloorDragContext? floorDragContext, out int floor, out bool extend) =>
        Draw(id, duration, clock, signatures, floorTimes, eventTracks, selectedFloor, rangeAnchor, editing, canSeek, playing,
            previousPlayhead, floorDragContext, out floor, out extend);

    private bool Draw(string id, double? duration, EditorBeatClock? clock, EditorTimeSignatures? signatures,
        ReadOnlySpan<double> floorTimes, ReadOnlySpan<TimelineEventTrack> eventTracks, int selectedFloor, int? rangeAnchor, bool editing, bool canSeek,
        bool playing, double previousPlayhead, TimelineFloorDragContext? floorDragContext, out int floor, out bool extend)
    {
        floor = -1;
        extend = false;
        RangeDragTarget = null;
        RangeClearedBySeek = false;
        HoveringPlaybackRange = false;
        PickedEventGroup = null;
        PickedTimeSignatureBeat = null;
        ResetCameraCurveInput();
        int cameraRow = -1;
        for (int row = 0; row < eventTracks.Length; row++)
            if (eventTracks[row].Label == "TimelineCameraEvents")
                cameraRow = row + 1;
        float curveHeight = cameraRow >= 0 ? CameraCurveHeight : 0;
        float height = RulerHeight + TrackHeight * TrackCount + curveHeight;
        ImVec2 avail = ImGui.GetContentRegionAvail();
        ImVec2 size = WidgetDraw.V2(Math.Max(1, avail.x), height);
        ImVec2 origin = ImGui.GetCursorScreenPos();

        ImDrawList* draw = ImGui.GetWindowDrawList();
        ImVec2 max = WidgetDraw.V2(origin.x + size.x, origin.y + size.y);

        float rounding = ImGui.GetStyle()->FrameRounding;
        WidgetDraw.Panel(draw, in origin, in max, WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_ChildBg), rounding);

        ImGui.PushID(id);
        ImGui.InvisibleButton("##timeline", in size);
        bool hovered = ImGui.IsItemHovered() != 0;
        bool active = ImGui.IsItemActive() != 0;
        ImGui.PopID();

        float gutter = clock is null ? 0 : LaneLabelWidth(eventTracks, size.x);
        if (gutter > 0)
        {
            DrawLaneLabels(draw, origin, gutter, eventTracks, cameraRow, curveHeight);
            origin.x += gutter;
            size.x -= gutter;
        }

        int left = (int)ImGuiMouseButton.ImGuiMouseButton_Left;
        bool clicked = ImGui.IsMouseClicked(left) != 0;
        bool released = ImGui.IsMouseReleased(left) != 0;
        bool dragging = canSeek && active && ImGui.IsMouseDragging(left, 4f) != 0;
        bool finishRange = canSeek && _rangeDragStart.HasValue && _rangeDragMoved && released;
        ImGuiIO* io = ImGui.GetIO();
        ImVec2 mouse = ImGui.GetMousePos();
        hovered &= mouse.x >= origin.x;
        bool onMeterBand = hovered && clock is not null &&
            mouse.y >= origin.y + TimeSignatureBandOffset && mouse.y < origin.y + BeatBandOffset;
        bool onFloors = mouse.y >= origin.y + RulerHeight && mouse.y < origin.y + RulerHeight + TrackHeight;
        if (!canSeek || !active && !finishRange)
        {
            _rangeDragStart = null;
            _rangeDragMoved = false;
            _floorRangeGesture = false;
        }
        if (duration is double chartEnd && canSeek && active && clicked && hovered)
        {
            if (io->KeyCtrl != 0)
                _rangeDragStart = Math.Clamp(TimeAt(mouse.x, origin.x, size.x), 0, chartEnd);
            else
                _floorRangeGesture = editing && onFloors && io->KeyShift != 0;
        }
        if (!canSeek) _chartGestureStartedInPlot = false;
        else if (clicked && active) _chartGestureStartedInPlot = hovered;
        UpdateFloorPress(floorDragContext, clicked && active && hovered && onFloors && io->KeyCtrl == 0 &&
            io->KeyShift == 0 && io->KeySuper == 0, active, released, mouse.x, origin, size.x, selectedFloor);
        dragging &= _chartGestureStartedInPlot && !CameraCurveGesture;
        bool playheadMoved = false;
        bool wheel = hovered && AllowZoom && MathF.Abs(io->MouseWheel) > 0.001f;

        if (wheel)
        {
            if (duration.HasValue ? io->KeyShift != 0 : io->KeyCtrl != 0)
                ViewStart -= io->MouseWheel * ViewLength * 0.05;
            else
            {
                double zoom = Math.Exp(-io->MouseWheel * 0.15);
                double newLength = Math.Clamp(ViewLength * zoom, MinimumViewLength,
                    duration is double limit ? Math.Max(MinimumViewLength, limit) : 3600.0);
                double anchor = ViewStart + Math.Clamp((mouse.x - origin.x) / size.x, 0.0, 1.0) * ViewLength;
                ViewStart = anchor - (anchor - ViewStart) * (newLength / ViewLength);
                ViewLength = newLength;
            }
        }
        if (duration is double end)
        {
            ViewLength = Math.Clamp(ViewLength, MinimumViewLength, Math.Max(MinimumViewLength, end));
            ViewStart = TimelineNavigation.ClampStart(ViewStart, ViewLength, end);
            double margin = Math.Min(.18, 64 / (double)size.x);
            if (dragging || active && _floorPointDragging)
            {
                double pointer = (mouse.x - origin.x) / (double)size.x;
                ViewStart = TimelineNavigation.DragScroll(ViewStart, ViewLength, end, pointer, margin, io->DeltaTime);
            }
            else if (!wheel && (!active || !canSeek))
            {
                ViewStart = TimelineNavigation.KeepPlayheadInView(ViewStart, ViewLength, end,
                    Playhead, previousPlayhead, margin, playing);
            }
        }

        bool floorPressOwned = _floorPress is not null;
        (int clickedFloor, bool clearRange) = ResolveFloorPress(released, mouse.x, origin, size.x, io->KeyAlt != 0);
        ImDrawList.PushClipRect(draw, origin, max, 1);
        DrawTracks(draw, in origin, in size, hovered ? mouse.y : float.NegativeInfinity, cameraRow, curveHeight);
        DrawWaveform(draw, origin, size.x);
        DrawRuler(draw, in origin, in size, clock is null ? RulerHeight : TimeRulerHeight);
        if (clock is not null && signatures is not null)
        {
            DrawTimeSignatureBand(draw, origin, size.x, clock, signatures, mouse.x, onMeterBand, !active,
                canSeek && !playing && active && clicked && io->KeyCtrl == 0 && io->KeyShift == 0);
            if (PickedTimeSignatureBeat.HasValue) _chartGestureStartedInPlot = false;
            DrawBeatGrid(draw, origin, size, clock, signatures);
            DrawFloorMarkers(draw, origin, size, floorTimes, selectedFloor, rangeAnchor);
            DrawEventTracks(draw, origin, size, eventTracks, hovered, canSeek && active && clicked && io->KeyShift == 0 &&
                !SelectingPlaybackRange, !SelectingPlaybackRange && !dragging, cameraRow, curveHeight);
            if (curveHeight > 0 && DrawCameraCurves(draw, origin, size.x,
                    RowTop(origin.y, cameraRow, cameraRow, curveHeight) + TrackHeight, curveHeight,
                    hovered, active && clicked && canSeek))
            {
                clicked = dragging = false;
                _rangeDragStart = null;
                _chartGestureStartedInPlot = false;
            }
        }
        if (_rangeDragStart is double start && duration is double chartLength && (dragging || finishRange))
        {
            _rangeDragMoved = true;
            double target = Math.Clamp(TimeAt(Math.Clamp(mouse.x, origin.x, max.x), origin.x, size.x), 0, chartLength);
            PlaybackRange = new(Math.Min(start, target), Math.Max(start, target));
            RangeDragTarget = target;
            Playhead = target;
        }
        if (duration.HasValue && PlaybackRange is { IsValid: true } range)
        {
            HoveringPlaybackRange = hovered && mouse.x >= XAt(range.Start, origin.x, size.x) - 2 &&
                mouse.x <= XAt(range.End, origin.x, size.x) + 2;
            if (clearRange || !floorPressOwned && canSeek && clicked && active && hovered && PickedTimeSignatureBeat is null &&
                !SelectingPlaybackRange && !_floorRangeGesture && !HoveringPlaybackRange)
            {
                RangeClearedBySeek = true;
                PlaybackRange = null;
            }
            else DrawPlaybackRange(draw, origin, size, range);
        }
        DrawClips(draw, in origin, in size, ref playheadMoved);
        ClipsModified = playheadMoved;

        if (duration is double length && clock is not null && signatures is not null)
        {
            bool snap = io->KeyShift != 0;
            if (!floorPressOwned && !SelectingPlaybackRange && (hovered && onFloors && !dragging || _floorRangeGesture && dragging))
            {
                double time = TimeAt(Math.Clamp(mouse.x, origin.x, max.x), origin.x, size.x);
                int nearest = TimelineFloorTimes.Nearest(floorTimes, time,
                    _floorRangeGesture ? double.PositiveInfinity : ViewLength * 8 / size.x, selectedFloor);
                if (nearest >= 0 && floorTimes[nearest] >= 0)
                {
                    if (!active)
                        WidgetDraw.ItemTooltip(L.F("TimelineFloorAtTime", nearest, FormatPosition(floorTimes[nearest])));
                    if (canSeek && active && (clicked && !snap || _floorRangeGesture) &&
                        (clicked || nearest != selectedFloor))
                    {
                        floor = nearest;
                        extend = _floorRangeGesture;
                    }
                }
            }
            if (clickedFloor >= 0)
            {
                floor = clickedFloor;
                Playhead = Math.Clamp(floorTimes[floor], 0, length);
                playheadMoved = true;
            }
            else if (canSeek && active && _chartGestureStartedInPlot && PickedEventGroup is null && !SelectingPlaybackRange && (clicked || dragging) &&
                (!_floorRangeGesture || floor >= 0))
            {
                float x = Math.Clamp(mouse.x, origin.x, max.x);
                double time = floor >= 0 ? Math.Clamp(floorTimes[floor], 0, length)
                    : TimelineNavigation.SeekTime(TimeAt(x, origin.x, size.x), length, snap, clock, signatures);
                playheadMoved = floor >= 0 || Math.Abs(time - Playhead) > 1e-7;
                Playhead = time;
                if (snap)
                {
                    double beatPosition = clock.BeatAt(time);
                    if (beatPosition >= 0)
                    {
                        var (measure, beat) = signatures.PositionAt(beatPosition);
                        ImGui.SetTooltip($"{FormatPosition(time)} · {L.F("TimelineMeasure", measure, beat)}");
                    }
                }
            }
            if (hovered && !active && (!onMeterBand && mouse.y < origin.y + RulerHeight || onFloors && editing && snap))
                WidgetDraw.ItemTooltip(L.T(onFloors ? "TimelineFloorRangeHelp" : "TimelineHelp"));
        }
        else if (hovered && clicked)
        {
            if (mouse.y - origin.y <= RulerHeight)
            {
                Playhead = TimeAt(mouse.x, origin.x, size.x);
                playheadMoved = true;
            }
        }

        DrawPlayhead(draw, in origin, in size);
        DrawFloorDragPreview(draw, origin, size);
        ImDrawList.PopClipRect(draw);

        ImVec2 outerOrigin = WidgetDraw.V2(origin.x - gutter, origin.y);
        WidgetDraw.Outline(draw, in outerOrigin, in max, WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Border), rounding);
        return playheadMoved;
    }

    private void DrawPlaybackRange(ImDrawList* draw, ImVec2 origin, ImVec2 size, PlaybackRange range)
    {
        float start = XAt(range.Start, origin.x, size.x);
        float end = XAt(range.End, origin.x, size.x);
        float right = origin.x + size.x;
        if (end < origin.x || start > right)
            return;
        uint color = CustomThemeColor("TimelineRange");
        ImDrawList.AddRectFilled(draw, WidgetDraw.V2(Math.Max(start, origin.x), origin.y),
            WidgetDraw.V2(Math.Min(end, right), origin.y + size.y), WidgetDraw.WithAlpha(color, .21f));
        Marker(start, "A");
        Marker(end, "B");

        void Marker(float x, string label)
        {
            if (x < origin.x || x > right) return;
            ImDrawList.AddLine(draw, WidgetDraw.V2(x, origin.y), WidgetDraw.V2(x, origin.y + size.y), color,
                Theme?.Size("TimelineRangeWidth", 2) ?? 2);
            ImDrawList.AddText(draw, WidgetDraw.V2(x + 3, origin.y + size.y - ImGui.GetTextLineHeight()), color, label);
        }
    }

    private float RowTop(float origin, int row, int cameraRow, float curveHeight) =>
        origin + RulerHeight + row * TrackHeight + (row > cameraRow ? curveHeight : 0);

    private void DrawTracks(ImDrawList* draw, in ImVec2 origin, in ImVec2 size, float hoveredY, int cameraRow, float curveHeight)
    {
        uint separator = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Separator);
        float right = origin.x + size.x;
        for (int i = 0; i < TrackCount; i++)
        {
            float y = RowTop(origin.y, i, cameraRow, curveHeight);
            bool hovered = hoveredY >= y && hoveredY < y + TrackHeight;
            if (hovered || i % 2 == 0)
                ImDrawList.AddRectFilled(draw, WidgetDraw.V2(origin.x, y), WidgetDraw.V2(right, y + TrackHeight),
                    WidgetDraw.ThemeColor(hovered ? ImGuiCol.ImGuiCol_FrameBgHovered : ImGuiCol.ImGuiCol_FrameBg, .48f));
            ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, y), WidgetDraw.V2(right, y), separator, 1f);
        }
    }

    private void DrawRuler(ImDrawList* draw, in ImVec2 origin, in ImVec2 size, float height)
    {
        (double step, int minorPerMajor) = ChooseTickStep(size.x);
        uint tickColor = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text, 0.62f);

        double first = Math.Floor(ViewStart / step);
        double last = Math.Floor((ViewStart + ViewLength) / step);

        for (double index = first; index <= last; index++)
        {
            double t = index * step;
            float x = XAt(t, origin.x, size.x);
            if (x >= origin.x && x <= origin.x + size.x)
            {
                ImVec2 top = WidgetDraw.V2(x, origin.y + height - 6f);
                ImVec2 bottom = WidgetDraw.V2(x, origin.y + height);
                ImDrawList.AddLine(draw, in top, in bottom, tickColor, 1f);

                string label = FormatPosition(t);
                ImVec2 labelPos = WidgetDraw.V2(x + 3f, origin.y + 2f);
                ImDrawList.AddText(draw, in labelPos, tickColor, label);
            }

            for (int m = 1; m < minorPerMajor; m++)
            {
                float minorX = XAt(t + step * m / minorPerMajor, origin.x, size.x);
                if (minorX < origin.x || minorX > origin.x + size.x) continue;
                ImVec2 minorTop = WidgetDraw.V2(minorX, origin.y + height - 3f);
                ImVec2 minorBottom = WidgetDraw.V2(minorX, origin.y + height);
                ImDrawList.AddLine(draw, in minorTop, in minorBottom, WidgetDraw.WithAlpha(tickColor, 0.6f), 1f);
            }
        }
    }

    private void DrawTimeSignatureBand(ImDrawList* draw, ImVec2 origin, float width, EditorBeatClock clock,
        EditorTimeSignatures signatures, float mouseX, bool hovered, bool tooltip, bool pick)
    {
        const float inset = 4f;
        float top = origin.y + TimeSignatureBandOffset;
        float bottom = top + TimeSignatureHeight;
        float right = origin.x + width;
        float textY = top + (TimeSignatureHeight - ImGui.GetTextLineHeight()) * .5f;
        uint accent = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_SliderGrabActive);
        uint divider = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Separator);
        ImDrawList.AddRectFilled(draw, WidgetDraw.V2(origin.x, top), WidgetDraw.V2(right, bottom),
            WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_FrameBg, .62f));
        ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, bottom), WidgetDraw.V2(right, bottom), divider, 1);

        double viewEnd = ViewStart + ViewLength;
        var changes = signatures.Changes;
        int first = signatures.IndexAt(clock.BeatAt(ViewStart));
        for (int index = first; index < changes.Count; index++)
        {
            var change = changes[index];
            double time = clock.TimeAt(change.Beat);
            if (index != first && time >= viewEnd) break;

            float x = index == first ? origin.x : XAt(time, origin.x, width);
            float end = index + 1 < changes.Count
                ? XAt(Math.Min(viewEnd, clock.TimeAt(changes[index + 1].Beat)), origin.x, width) : right;
            if (end <= x) continue;

            if (index != first)
                ImDrawList.AddLine(draw, WidgetDraw.V2(x, top), WidgetDraw.V2(x, bottom), accent, 1);

            string signature = change.Signature.ToString();
            string fullLabel = change.TimelineBpm is double bpm ? $"{signature} · {bpm:G8} BPM" : signature;
            float available = end - x - 2f * inset;
            float labelWidth = ImGui.CalcTextSize(fullLabel).x;
            string label = fullLabel;
            if (labelWidth > available && change.TimelineBpm.HasValue)
            {
                label = signature;
                labelWidth = ImGui.CalcTextSize(label).x;
            }
            bool textFits = labelWidth <= available;
            if (textFits)
                ImDrawList.AddText(draw, WidgetDraw.V2(x + inset, textY), accent, label);

            if (!hovered || mouseX < x || mouseX >= end) continue;
            if (tooltip)
                WidgetDraw.ItemTooltip($"{fullLabel} · {FormatPosition(Math.Max(0, time))}");
            if (pick && mouseX < x + (textFits ? labelWidth + 2f * inset : 2f * inset))
                PickedTimeSignatureBeat = change.Beat;
        }
    }

    private void DrawBeatGrid(ImDrawList* draw, ImVec2 origin, ImVec2 size,
        EditorBeatClock clock, EditorTimeSignatures signatures)
    {
        double startBeat = Math.Max(0, clock.BeatAt(ViewStart));
        double endBeat = clock.BeatAt(ViewStart + ViewLength);
        if (!double.IsFinite(startBeat) || !double.IsFinite(endBeat) || endBeat < startBeat)
            return;

        float top = origin.y + BeatBandOffset;
        float bottom = origin.y + RulerHeight;
        uint bars = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text, .54f);
        uint beats = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text, .23f);
        var changes = signatures.Changes;
        double minimumSpacing = Math.Max(0, endBeat - startBeat) * 25 / size.x;
        float nextLabel = origin.x;
        for (int index = signatures.IndexAt(startBeat); index < changes.Count; index++)
        {
            var change = changes[index];
            if (change.Beat > endBeat)
                break;
            double begin = Math.Max(startBeat, change.Beat);
            double end = index + 1 < changes.Count ? Math.Min(endBeat, changes[index + 1].Beat - 1e-8) : endBeat;
            double measureLength = change.Signature.MeasureLength;
            double lead = Math.Ceiling((begin - change.Beat) / measureLength - 1e-7);
            double stride = Math.Max(1, Math.Ceiling(minimumSpacing / measureLength));
            double first = Math.Max(0, Math.Ceiling(lead / stride) * stride);
            for (double measure = first; change.Beat + measure * measureLength <= end; measure += stride)
                Mark(change.Beat + measure * measureLength, bars, top, (change.Measure + measure).ToString("0"));
            double beatLength = change.Signature.BeatLength;
            if (beatLength * 2.5 < minimumSpacing)
                continue;
            double firstBeat = Math.Max(0, Math.Ceiling((begin - change.Beat) / beatLength - 1e-7));
            for (double beat = firstBeat; change.Beat + beat * beatLength <= end; beat++)
                if (beat % change.Signature.Numerator != 0)
                    Mark(change.Beat + beat * beatLength, beats, bottom - 5, null);
        }

        void Mark(double beat, uint color, float y, string? label)
        {
            float x = XAt(clock.TimeAt(beat), origin.x, size.x);
            ImDrawList.AddLine(draw, WidgetDraw.V2(x, y), WidgetDraw.V2(x, bottom), color, 1f);
            if (label is not null && x + 4 >= nextLabel)
            {
                ImDrawList.AddText(draw, WidgetDraw.V2(x + 4, top), color, label);
                nextLabel = x + ImGui.CalcTextSize(label).x + 10;
            }
        }
    }

    private void DrawFloorMarkers(ImDrawList* draw, ImVec2 origin, ImVec2 size,
        ReadOnlySpan<double> floorTimes, int selectedFloor, int? rangeAnchor)
    {
        float top = origin.y + RulerHeight;
        float middle = top + TrackHeight * .5f;
        uint normal = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text, .64f);
        uint selected = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_CheckMark);
        if (rangeAnchor is int anchor && (uint)anchor < (uint)floorTimes.Length &&
            (uint)selectedFloor < (uint)floorTimes.Length)
        {
            float a = XAt(floorTimes[Math.Min(anchor, selectedFloor)], origin.x, size.x);
            float b = XAt(floorTimes[Math.Max(anchor, selectedFloor)], origin.x, size.x);
            ImDrawList.AddRectFilled(draw, WidgetDraw.V2(a - 4, top), WidgetDraw.V2(b + 4, top + TrackHeight),
                WidgetDraw.WithAlpha(selected, .26f));
        }
        double end = ViewStart + ViewLength;
        double grouping = ViewLength * 6 / size.x;
        float nextLabel = origin.x;
        int first = TimelineFloorTimes.LowerBound(floorTimes, ViewStart);
        for (int index = first; index < floorTimes.Length && floorTimes[index] <= end;)
        {
            double time = floorTimes[index];
            int next = TimelineFloorTimes.LowerBound(floorTimes, time + grouping, index + 1);
            float x = XAt(time, origin.x, size.x);
            bool group = next - index > 1 && floorTimes[index + 1] <= end;
            if (group)
            {
                ImDrawList.AddLine(draw, WidgetDraw.V2(x, middle - 5), WidgetDraw.V2(x, middle + 5), normal, 2f);
            }
            else
            {
                Diamond(x, normal);
                if (x >= nextLabel)
                {
                    string label = $"#{index}";
                    float labelWidth = ImGui.CalcTextSize(label).x;
                    double nextTime = next < floorTimes.Length ? Math.Min(floorTimes[next], end) : end;
                    if (XAt(nextTime, origin.x, size.x) - x >= labelWidth + 13)
                    {
                        ImDrawList.AddText(draw, WidgetDraw.V2(x + 7, middle - ImGui.GetTextLineHeight() * .5f), normal, label);
                        nextLabel = x + labelWidth + 13;
                    }
                }
            }
            index = next;
        }
        if ((uint)selectedFloor < (uint)floorTimes.Length && floorTimes[selectedFloor] >= ViewStart &&
            floorTimes[selectedFloor] <= end)
            Diamond(XAt(floorTimes[selectedFloor], origin.x, size.x), selected);

        void Diamond(float x, uint color)
        {
            var left = WidgetDraw.V2(x - 4, middle);
            var right = WidgetDraw.V2(x + 4, middle);
            ImDrawList.AddTriangleFilled(draw, left, WidgetDraw.V2(x, middle - 4), right, color);
            ImDrawList.AddTriangleFilled(draw, left, right, WidgetDraw.V2(x, middle + 4), color);
        }
    }

    private void DrawClips(ImDrawList* draw, in ImVec2 origin, in ImVec2 size, ref bool changed)
    {
        ImVec2 mouse = ImGui.GetMousePos();
        bool leftDown = ImGui.IsMouseDown((int)ImGuiMouseButton.ImGuiMouseButton_Left) != 0;
        bool leftClicked = ImGui.IsMouseClicked((int)ImGuiMouseButton.ImGuiMouseButton_Left) != 0;

        foreach (TimelineClip clip in _clips)
        {
            float x0 = XAt(clip.Start, origin.x, size.x);
            float x1 = XAt(clip.Start + clip.Duration, origin.x, size.x);

            // Skip clips outside the visible range
            if (x1 < origin.x || x0 > origin.x + size.x)
            {
                continue;
            }

            x0 = MathF.Max(x0, origin.x);
            x1 = MathF.Min(x1, origin.x + size.x);

            float y0 = origin.y + RulerHeight + clip.Track * TrackHeight + 3f;
            float y1 = y0 + TrackHeight - 6f;

            ImVec2 clipMin = WidgetDraw.V2(x0, y0);
            ImVec2 clipMax = WidgetDraw.V2(x1, y1);

            bool isHovered = mouse.x >= x0 && mouse.x <= x1 && mouse.y >= y0 && mouse.y <= y1;

            if (isHovered && leftClicked)
            {
                Selected = clip;
                // Remember where inside the clip the drag started so it does not jump
                double grabTime = TimeAt(mouse.x, origin.x, size.x);
                _drag[clip] = (clip.Start, grabTime - clip.Start);
            }

            bool isDragging = _drag.ContainsKey(clip) && leftDown;

            uint color = WidgetDraw.U32(clip.Color);
            if (clip == Selected)
            {
                color = WidgetDraw.Blend(color, WidgetDraw.U32(1f, 1f, 1f), 0.18f);
            }
            else if (isHovered)
            {
                color = WidgetDraw.Blend(color, WidgetDraw.U32(1f, 1f, 1f), 0.08f);
            }

            WidgetDraw.Panel(draw, in clipMin, in clipMax, color, 3f);

            // Clip the label inside the block
            ImGui.PushClipRect(in clipMin, in clipMax, 1);
            ImVec2 textPos = WidgetDraw.V2(clipMin.x + 5f, clipMin.y + (y1 - y0 - ImGui.GetTextLineHeight()) * 0.5f);
            ImDrawList.AddText(draw, in textPos, WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text), clip.Label);
            ImGui.PopClipRect();

            WidgetDraw.Outline(draw, in clipMin, in clipMax, WidgetDraw.WithAlpha(WidgetDraw.U32(1f, 1f, 1f), 0.25f), 3f);

            if (isDragging && _drag.TryGetValue(clip, out (double Start, double GrabOffset) drag))
            {
                double pointer = TimeAt(mouse.x, origin.x, size.x) - drag.GrabOffset;

                if (SnapInterval > 0)
                {
                    pointer = Math.Round(pointer / SnapInterval) * SnapInterval;
                }

                if (Math.Abs(clip.Start - pointer) > 1e-9)
                {
                    clip.Start = pointer;
                    changed = true;
                }
            }

            if (!leftDown)
            {
                _drag.Remove(clip);
            }
        }
    }

    private void DrawPlayhead(ImDrawList* draw, in ImVec2 origin, in ImVec2 size)
    {
        float x = XAt(Playhead, origin.x, size.x);
        if (x < origin.x || x > origin.x + size.x)
        {
            return;
        }

        uint color = CustomThemeColor("TimelinePlayhead");
        ImVec2 top = WidgetDraw.V2(x, origin.y);
        ImVec2 bottom = WidgetDraw.V2(x, origin.y + size.y);
        ImDrawList.AddLine(draw, in top, in bottom, color, Theme?.Size("TimelinePlayheadWidth", 1.5f) ?? 1.5f);

        // Playhead handle
        ImVec2 a = WidgetDraw.V2(x - 5f, origin.y);
        ImVec2 b = WidgetDraw.V2(x + 5f, origin.y);
        ImVec2 c = WidgetDraw.V2(x, origin.y + 7f);
        ImDrawList.AddTriangleFilled(draw, in a, in b, in c, color);
    }

    private float XAt(double time, float originX, float width)
        => originX + (float)((time - ViewStart) / ViewLength) * width;

    private double TimeAt(float x, float originX, float width)
        => ViewStart + (x - originX) / width * ViewLength;

    private (double Step, int MinorPerMajor) ChooseTickStep(float pixelWidth)
    {
        double widestTime = Math.Max(Math.Abs(ViewStart), Math.Abs(ViewStart + ViewLength));
        float spacing = Math.Max(90, ImGui.CalcTextSize(FormatPosition(-widestTime)).x + 12);
        double minimumStep = ViewLength * spacing / Math.Max(pixelWidth, 1f);
        foreach (double candidate in TickSteps)
        {
            if (candidate >= minimumStep)
                return (candidate, candidate >= 1 ? 5 : candidate >= .002 ? 2 : 1);
        }

        return (Math.Ceiling(minimumStep / TickSteps[^1]) * TickSteps[^1], 5);
    }

    internal static string FormatPosition(double seconds)
    {
        double milliseconds = Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        string sign = milliseconds < 0 ? "-" : "";
        milliseconds = Math.Abs(milliseconds);
        return string.Create(CultureInfo.InvariantCulture,
            $"{sign}{Math.Floor(milliseconds / 60000):00}:{milliseconds % 60000 / 1000:00.000}");
    }
}
