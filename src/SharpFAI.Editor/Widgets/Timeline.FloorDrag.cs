using ImGui4NET;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;

namespace SharpFAI.Editor.Widgets;

public sealed unsafe partial class Timeline
{
    private (TimelineFloorDragContext Context, TimelineFloorRetime Retime, float MouseX, double GrabOffset, bool ClearRange)? _floorPress;
    private bool _floorPointDragging;
    private (TimelineFloorRetime Retime, double Time)? _floorDragPreview;
    internal (TimelineFloorRetime Retime, double Time)? CompletedFloorDrag { get; private set; }

    internal void CancelFloorDrag()
    {
        _floorPress = null;
        _floorPointDragging = false;
        _floorDragPreview = null;
        CompletedFloorDrag = null;
    }

    private void UpdateFloorPress(TimelineFloorDragContext? context, bool canCapture, bool active, bool released,
        float mouseX, ImVec2 origin, float width, int selectedFloor)
    {
        CompletedFloorDrag = null;
        _floorDragPreview = null;
        if (context is not { } source || !active && !released || ImGui.IsKeyPressed(ImGuiKey.ImGuiKey_Escape, 0) != 0 ||
            _floorPress is { } held && held.Context != source)
        {
            CancelFloorDrag();
            return;
        }
        if (canCapture)
        {
            double pointerTime = TimeAt(mouseX, origin.x, width);
            int floor = TimelineFloorTimes.Nearest(source.Timing.EntryTimes, pointerTime, ViewLength * 8 / width, selectedFloor);
            if (source.Document.PrepareTimelineFloorRetime(floor, source.Timing, source.Duration) is { } retime)
            {
                bool clearRange = PlaybackRange is { IsValid: true } range &&
                    (mouseX < XAt(range.Start, origin.x, width) - 2 || mouseX > XAt(range.End, origin.x, width) + 2);
                _floorPress = (source, retime, mouseX, pointerTime - retime.OriginalTime, clearRange);
                _floorPointDragging = false;
                _chartGestureStartedInPlot = false;
            }
        }
        if (_floorPress is { } press && Math.Abs(mouseX - press.MouseX) >= 4f)
            _floorPointDragging = true;
    }

    private (int Floor, bool ClearRange) ResolveFloorPress(bool released, float mouseX, ImVec2 origin, float width,
        bool freeform)
    {
        if (_floorPress is not { } press)
            return (-1, false);
        if (_floorPointDragging)
        {
            double pointerTime = TimeAt(Math.Clamp(mouseX, origin.x, origin.x + width), origin.x, width) - press.GrabOffset;
            double? target = freeform
                ? press.Retime.Free(pointerTime)
                : press.Retime.Snap(pointerTime, press.Context.Clock, press.Context.Meters);
            if (target is double value)
                _floorDragPreview = (press.Retime, value);
        }
        if (!released)
            return (-1, false);

        CompletedFloorDrag = _floorDragPreview;
        bool click = !_floorPointDragging;
        _floorPress = null;
        _floorPointDragging = false;
        return click ? (press.Retime.Floor, press.ClearRange) : (-1, false);
    }

    private void DrawFloorDragPreview(ImDrawList* draw, ImVec2 origin, ImVec2 size)
    {
        if (_floorDragPreview is not { } preview) return;
        float x = XAt(preview.Time, origin.x, size.x);
        float y = origin.y + RulerHeight + TrackHeight * .5f;
        uint color = WidgetDraw.ThemeColor(ImGuiCol.ImGuiCol_SliderGrabActive);
        ImDrawList.AddLine(draw, WidgetDraw.V2(x, origin.y), WidgetDraw.V2(x, origin.y + size.y), color, 1f);
        ImDrawList.AddQuadFilled(draw, WidgetDraw.V2(x - 5, y), WidgetDraw.V2(x, y - 5),
            WidgetDraw.V2(x + 5, y), WidgetDraw.V2(x, y + 5), color);
        if (_floorPress is not null)
            ImGui.SetTooltip(L.F("TimelineFloorAtTime", preview.Retime.Floor, FormatPosition(preview.Time)));
    }
}
