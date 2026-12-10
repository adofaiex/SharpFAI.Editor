using ImGui4NET;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;

namespace SharpFAI.Editor.Widgets;

public sealed unsafe partial class Timeline
{
    private uint EventTrackColor(TimelineEventTrack track) => Theme is null ? track.Color :
        CustomThemeColor(track.Label switch
        {
            "TimelineTimingEvents" => "TimelineTimingEvents", "TimelineCameraEvents" => "TimelineCameraEvents",
            "Decorations" => "TimelineDecorations", _ => "TimelineEffects",
        });

    private bool _chartGestureStartedInPlot;
    internal TimelineEventGroup? PickedEventGroup { get; private set; }

    internal static float LaneLabelWidth(ReadOnlySpan<TimelineEventTrack> tracks, float available)
    {
        float width = Math.Max(ImGui.CalcTextSize(L.T("TimelineTileTrack")).x, ImGui.CalcTextSize(L.T("TimeSignature")).x);
        foreach (var track in tracks)
            width = Math.Max(width, ImGui.CalcTextSize(L.T(track.Label)).x +
                (track.Label == "TimelineCameraEvents" ? ImGui.GetTextLineHeight() + 14 : 0));
        return Math.Min(width + 18, available * .26f);
    }

    private void DrawLaneLabels(ImDrawList* draw, ImVec2 origin, float width, ReadOnlySpan<TimelineEventTrack> tracks,
        int cameraRow, float curveHeight)
    {
        float top = origin.y + RulerHeight;
        var end = WidgetDraw.V2(origin.x + width, top + TrackHeight * TrackCount + curveHeight);
        ImDrawList.PushClipRect(draw, origin, end, 1);
        ImDrawList.AddRectFilled(draw, origin, end, WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_WindowBg, .62f));
        uint divider = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Border);
        ImDrawList.AddLine(draw, WidgetDraw.V2(end.x, origin.y), end, divider, 1f);
        float textHeight = ImGui.GetTextLineHeight();
        float meterTop = origin.y + TimeSignatureBandOffset;
        float meterBottom = meterTop + TimeSignatureHeight;
        uint labelColor = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text, .8f);
        if (WaveformHeight > 0)
        {
            float waveTop = origin.y + TimeRulerHeight;
            ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, waveTop), WidgetDraw.V2(end.x, waveTop), divider, 1f);
            ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, meterTop), WidgetDraw.V2(end.x, meterTop), divider, 1f);
            ImDrawList.AddText(draw, WidgetDraw.V2(origin.x + 8, waveTop + (WaveformHeight - textHeight) * .5f),
                labelColor, L.T("TimelineWaveformTrack"));
        }
        ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, meterBottom), WidgetDraw.V2(end.x, meterBottom), divider, 1f);
        ImDrawList.AddText(draw, WidgetDraw.V2(origin.x + 8, meterTop + (TimeSignatureHeight - textHeight) * .5f),
            labelColor, L.T("TimeSignature"));
        ImDrawList.AddText(draw, WidgetDraw.V2(origin.x + 8, meterBottom + (top - meterBottom - textHeight) * .5f),
            labelColor, L.T("TimelineBeatTrack"));
        for (int row = 0; row < TrackCount; row++)
        {
            float y = RowTop(origin.y, row, cameraRow, curveHeight);
            ImDrawList.AddLine(draw, WidgetDraw.V2(origin.x, y), WidgetDraw.V2(end.x, y), divider, 1f);
            string label = L.T(row == 0 ? "TimelineTileTrack" : tracks[row - 1].Label);
            uint color = row == 0 ? WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_Text, .8f)
                : EventTrackColor(tracks[row - 1]);
            ImDrawList.AddText(draw, WidgetDraw.V2(origin.x + 8, y + (TrackHeight - textHeight) * .5f), color, label);
            if (row == cameraRow)
            {
                DrawCameraCurveToggle(draw, origin.x + 8 + ImGui.CalcTextSize(label).x, end.x, y);
                if (curveHeight > 0) DrawCameraCurveLabels(draw, origin.x, end.x, y + TrackHeight);
            }
        }
        ImDrawList.PopClipRect(draw);
    }

    private void DrawEventTracks(ImDrawList* draw, ImVec2 origin, ImVec2 size, ReadOnlySpan<TimelineEventTrack> tracks,
        bool hovered, bool pick, bool tooltip, int cameraRow, float curveHeight)
    {
        const float groupWidth = 12;
        const float hitRadius = 7;
        double groupSeconds = ViewLength * groupWidth / size.x;
        double viewEnd = ViewStart + ViewLength;
        float plotRight = origin.x + size.x;
        var mouse = ImGui.GetMousePos();
        for (int row = 0; row < tracks.Length; row++)
        {
            var track = tracks[row];
            uint trackColor = EventTrackColor(track);
            var events = track.Events;
            float y = RowTop(origin.y, row + 1, cameraRow, curveHeight);
            float middle = y + TrackHeight * .5f;
            int limit = TimelineEventTracks.LowerBound(events, Math.BitIncrement(viewEnd));
            bool onRow = hovered && mouse.y >= y && mouse.y < y + TrackHeight;
            var bestHit = (HasSpan: true, Distance: hitRadius, Duration: double.PositiveInfinity);
            TimelineEventGroup? group = null;
            // Include a marker whose start is before the viewport when its duration
            // still reaches the visible area. Searching only by start time would make
            // long running effects disappear while horizontally scrolling into them.
            for (int index = TimelineEventTracks.FirstIntersecting(events, ViewStart); index < limit;)
            {
                var marker = events[index];
                int next = Math.Min(limit, TimelineEventTracks.LowerBound(events, marker.Time + groupSeconds, index + 1));
                bool grouped = next > index + 1;
                var displayed = TimelineEventTracks.DisplayMarker(events.AsSpan(index, next - index));
                float x = XAt(displayed.Time, origin.x, size.x);
                float endX = XAt(displayed.End, origin.x, size.x);
                if (onRow && (pick || tooltip))
                {
                    float hitLeft = Math.Max(XAt(marker.Time, origin.x, size.x), origin.x);
                    float hitRight = Math.Min(Math.Max(endX, XAt(events[next - 1].Time, origin.x, size.x)), plotRight);
                    float distance = Math.Max(0, Math.Max(hitLeft - mouse.x, mouse.x - hitRight));
                    if (hitLeft <= hitRight && distance < hitRadius)
                    {
                        // Point markers take precedence over bars. Overlapping bars favor the shorter span.
                        var groupHit = (displayed.HasSpan, Distance: distance, displayed.Duration);
                        int preferredMember = -1;
                        int pointCount = 0;
                        if (displayed.HasSpan && grouped)
                        {
                            for (int member = index; member < next; member++)
                            {
                                var candidate = events[member];
                                if (candidate.Duration >= displayed.Duration) continue;

                                float start = Math.Max(XAt(candidate.Time, origin.x, size.x), origin.x);
                                float end = Math.Min(XAt(candidate.End, origin.x, size.x), plotRight);
                                if (start > end) continue;

                                float offset = Math.Max(0, Math.Max(start - mouse.x, mouse.x - end));
                                if (candidate.HasSpan ? offset > 0 : offset >= hitRadius) continue;

                                if (!candidate.HasSpan) pointCount++;
                                var memberHit = (candidate.HasSpan, offset, candidate.Duration);
                                int order = memberHit.CompareTo(groupHit);
                                if (order < 0)
                                {
                                    groupHit = memberHit;
                                    preferredMember = member;
                                }
                                else if (order == 0) preferredMember = -1;
                            }
                        }

                        if (groupHit.CompareTo(bestHit) < 0)
                        {
                            group = preferredMember >= 0 && pointCount <= 1
                                ? new(track, preferredMember, preferredMember + 1)
                                : new(track, index, next);
                            bestHit = groupHit;
                        }
                    }
                }

                uint color = displayed.Enabled || grouped ? trackColor : WidgetDraw.WithAlpha(trackColor, .36f);
                if (displayed.HasSpan && endX >= origin.x)
                {
                    float left = Math.Max(x, origin.x);
                    float right = Math.Min(Math.Max(endX, left + 4f), plotRight);
                    var min = WidgetDraw.V2(left, y + 1f);
                    var max = WidgetDraw.V2(right, y + TrackHeight - 1f);
                    WidgetDraw.Outline(draw, in min, in max, color, 2f);
                    string text = EditorCatalog.Name(displayed.Type);
                    var textSize = ImGui.CalcTextSize(text);
                    if (textSize.x + 14f <= right - left && textSize.y + 2f <= max.y - min.y)
                        ImDrawList.AddText(draw, WidgetDraw.V2((left + right - textSize.x) * .5f,
                            middle - textSize.y * .5f), color, text);
                }
                else if (!displayed.HasSpan)
                {
                    ImDrawList.AddQuadFilled(draw, WidgetDraw.V2(x, middle - 4), WidgetDraw.V2(x + 4, middle),
                        WidgetDraw.V2(x, middle + 4), WidgetDraw.V2(x - 4, middle), color);
                    float following = XAt(next < limit ? events[next].Time : viewEnd, origin.x, size.x);
                    if (!grouped && following - x >= 62)
                    {
                        string text = EditorCatalog.Name(marker.Type);
                        if (ImGui.CalcTextSize(text).x + 14 < following - x)
                            ImDrawList.AddText(draw, WidgetDraw.V2(x + 7, middle - ImGui.GetTextLineHeight() * .5f), color, text);
                    }
                }
                index = next;
            }

            if (group is not { } hit) continue;
            if (pick) PickedEventGroup = hit;
            if (tooltip)
                WidgetDraw.ItemTooltip(hit.Count == 1 ? EventLabel(events[hit.At(0)]) : L.F("TimelineEventGroup", hit.Count));
        }
    }

    internal static string EventLabel(TimelineEventMarker marker) =>
        $"{EditorCatalog.Name(marker.Type)} · {L.F("TimelineFloorAtTime", marker.Floor, FormatPosition(marker.Time))}";
}
