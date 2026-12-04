using ImGui4NET;
using OpenTK.Mathematics;
using SharpFAI.Editor.Canvas;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Overlays;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;
using SharpFAI.Editor.Widgets;
using SharpFAI.ModApi;
using SharpFAI.Player.Engine;
using UiVector = System.Numerics.Vector2;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private readonly EditorUiShaderRenderer _uiShaderRenderer = new();
    private readonly List<int> _antennaCandidates = [];
    private readonly record struct AntennaTarget(bool Decoration, int Index);
    private readonly record struct AntennaTile(ReadOnlyMemory<Vector2> Outline, Vector2 Scale, Vector2 Target, float Top);
    private readonly OutlinePointBuffer _sceneAntennaPoints = new();
    private (bool Chinese, int Events, int? Decorations) _antennaCountKey;
    private string? _antennaCountText;
    private readonly record struct AntennaLabel(string Text, uint Color);
    private readonly AntennaLabelLayout _decorationLabelLayout = new();
    private readonly Dictionary<AntennaTarget, AntennaTile> _antennaTiles = [];
    private readonly Dictionary<AntennaTarget, AntennaLabel> _antennaLabels = [];
    private readonly Dictionary<int, (double? Before, double? After)> _antennaBpms = [];
    private (EditorDocument Document, int Version, LevelRenderer.PlaybackTimeline? Timing) _antennaRevision;

    private void DrawFloorAntennas(ImDrawList* draw, ImVec2 start, ImVec2 end, LevelRenderer renderer,
        FloorRegion? coverage = null, SceneViewCamera.Projection? projection = null)
    {
        if (_playbackFramePending) return;
        if (_chartAntennaFilter is not null)
        {
            DrawChartAntennas(draw, start, end, renderer, coverage, projection);
            return;
        }

        var entries = _modUi?.Host.Entries<Func<FloorOverlayFrame, IReadOnlyList<FloorAntenna>>>(UiHost.Editor);
        if (entries is not { Count: > 0 })
        {
            _antennaRevision = default;
            _antennaBpms.Clear();
            return;
        }
        float width = end.x - start.x, height = end.y - start.y;
        if (width <= 0 || height <= 0) return;

        var viewport = new Vector2(width, height);
        var anchors = new List<FloorOverlayAnchor>();
        var floorsByPosition = new Dictionary<UiVector, int>();
        _antennaTiles.Clear();
        _antennaLabels.Clear();
        _sceneAntennaPoints.Reset();
        int visibleEvents = 0;
        var timing = renderer.EditorTiming;
        var revision = (_document, _document.PlaybackVersion, timing);
        if (_antennaRevision != revision)
        {
            _antennaBpms.Clear();
            _antennaRevision = revision;
        }
        if (projection is { } view && coverage is { } region)
        {
            renderer.CollectSceneTiles(region, _playbackView == PlaybackView.Edit ? _floor : renderer.CurrentIndex,
                VisibleFloorIndex.MinimumFloorCount, _antennaCandidates);
            foreach (int floor in _antennaCandidates)
                if (HasFloorAntennaEvents(floor)) AddSceneTile(floor, view);
        }
        else
        {
            foreach (var outline in renderer.PresentedFloorOutlines)
                AddTile(outline.Floor, outline.NormalizedPoints.Span, viewport, outline.Clockwise, outline.NormalizedPoints);
        }

        var frame = new FloorOverlayFrame(anchors.AsReadOnly());
        bool active = false;
        foreach (var entry in entries)
        {
            using var lease = entry.Acquire();
            if (lease is null) continue;
            try
            {
                foreach (var antenna in entry.Value(frame))
                {
                    int floor;
                    if (antenna.Floor is { } explicitFloor) floor = explicitFloor;
                    else if (!floorsByPosition.TryGetValue(antenna.NormalizedPosition, out floor)) continue;
                    var key = new AntennaTarget(false, floor);
                    if (_antennaTiles.ContainsKey(key) && !string.IsNullOrWhiteSpace(antenna.Text))
                        _antennaLabels.TryAdd(key, new(antenna.Text, antenna.Color));
                }
                active = true;
            }
            catch (Exception error) { entry.Report(error); }
        }
        if (active)
            DrawAntennaHud(draw, start, end, AntennaCountText(visibleEvents));

        void AddSceneTile(int floor, SceneViewCamera.Projection view)
        {
            if (!renderer.TryGetFloorOverlayTile(floor, out var tile, out bool clockwise)) return;
            var pivot = _sceneCamera.Pivot;
            Vector3 center = new((float)(tile.Center.X - pivot.X), (float)(tile.Center.Y - pivot.Y), (float)-pivot.Z);
            var outline = SceneFloorOutline(tile.Shape);
            Span<Vector2> projected = stackalloc Vector2[outline.Length * 2];
            int count = ProjectSceneFloor(view, tile, center, outline, projected);
            AddTile(floor, projected[..count], Vector2.One, clockwise);
        }

        void AddTile(int floor, ReadOnlySpan<Vector2> outline, Vector2 scale, bool clockwise, ReadOnlyMemory<Vector2> storage = default)
        {
            if (!TryAddAntennaTile(new(false, floor), outline, scale, viewport, storage, out var target)) return;

            var (speed, twirl) = _document.FloorAntennaEvents(floor);
            visibleEvents += speed + twirl;
            (double? Before, double? After) bpm = default;
            if (speed > 0 && !_antennaBpms.TryGetValue(floor, out bpm))
                _antennaBpms[floor] = bpm = SetSpeedTempo.AntennaBpms(timing, floor, _document.Events(floor));
            UiVector normalized = new(target.X / width, target.Y / height);
            floorsByPosition.TryAdd(normalized, floor);
            anchors.Add(new(floor, normalized, bpm.Before, bpm.After, twirl > 0 ? clockwise : null)
                { HasSetSpeed = speed > 0 });
        }
    }

    private bool HasFloorAntennaEvents(int floor) => _document.FloorAntennaEvents(floor) != (0, 0);

    private bool TryAddAntennaTile(AntennaTarget key, ReadOnlySpan<Vector2> outline, Vector2 scale,
        Vector2 viewport, ReadOnlyMemory<Vector2> storage, out Vector2 target)
    {
        target = default;
        if (_antennaTiles.ContainsKey(key) ||
            !FloorAntennaLayout.TryLocate(outline, viewport / scale, out target, out float top)) return false;
        target *= scale;
        _antennaTiles.Add(key, new(storage.IsEmpty ? _sceneAntennaPoints.Copy(outline) : storage, scale, target, top * scale.Y));
        return true;
    }

    private string AntennaCountText(int events, int? decorations = null)
    {
        bool chinese = L.IsChinese;
        var key = (chinese, events, decorations);
        if (_antennaCountText is not null && _antennaCountKey == key) return _antennaCountText;
        _antennaCountKey = key;
        return _antennaCountText = (chinese, decorations) switch
        {
            (true, int count) => $"时间事件：{events}　装饰物：{count}",
            (false, int count) => $"Timing events: {events}  Decorations: {count}",
            (true, null) => $"可见事件：{events}",
            _ => $"Visible events: {events}",
        };
    }

    private void DrawAntennaHud(ImDrawList* draw, ImVec2 start, ImVec2 end, string count)
    {
        var window = ImGui.GetCurrentContext()->CurrentWindow;
        float barTop = window->Pos.y, barBottom = barTop + window->TitleBarHeight;
        if (window->DockNode != null && window->DockNode->TabBar != null)
        {
            var bar = window->DockNode->TabBar->BarRect;
            barTop = bar.Min.y;
            barBottom = bar.Max.y;
        }
        if (!(barBottom > barTop))
        {
            barTop = start.y;
            barBottom = Math.Min(end.y, start.y + ImGui.GetFrameHeight());
        }
        ImVec2 center = WidgetDraw.V2(window->Pos.x + window->Size.x * .5f, (barTop + barBottom) * .5f);
        uint shadow = WidgetDraw.U32(10, 15, 24, 220);
        float padding = 4 * _uiScale;
        ImVec2 countSize = ImGui.CalcTextSize(count);
        var countPosition = WidgetDraw.V2(center.x - countSize.x * .5f, center.y - countSize.y * .5f);
        float labelLeft = start.x + padding, labelTop = start.y + padding;
        _decorationLabelLayout.Reset(end.x - labelLeft - padding, end.y - labelTop,
            MathF.Ceiling(ImGui.GetTextLineHeight() + padding));
        _decorationLabelLayout.Reserve(countPosition.x - labelLeft, countPosition.y - labelTop, countSize.x, countSize.y);

        var clipped = window->OuterRectClipped;
        ImDrawList.PushClipRect(draw, WidgetDraw.V2(clipped.Min.x, Math.Min(barTop, clipped.Min.y)),
            WidgetDraw.V2(clipped.Max.x, Math.Min(end.y, clipped.Max.y)), 0);
        try
        {
            foreach (var (floor, antenna) in _antennaLabels)
            {
                ImVec2 target = ToScreen(_antennaTiles[floor].Target);
                uint rayColor = (antenna.Color & 0x00ffffffu) | ((antenna.Color >> 24) * 3 / 5 << 24);
                ImDrawList.AddLine(draw, center, target, shadow, 2.5f * _uiScale);
                ImDrawList.AddLine(draw, center, target, rayColor, _uiScale);
            }

            ImDrawList.PushClipRect(draw, start, end, 1);
            try
            {
                foreach (var (floor, antenna) in _antennaLabels)
                {
                    var tile = _antennaTiles[floor];
                    var outline = tile.Outline.Span;
                    DrawOutline(outline, tile.Scale, shadow, 3.5f * _uiScale);
                    DrawOutline(outline, tile.Scale, antenna.Color, 1.5f * _uiScale);
                }
                foreach (var (key, label) in _antennaLabels)
                {
                    if (key.Decoration) continue;
                    var tile = _antennaTiles[key];
                    ImVec2 size = ImGui.CalcTextSize(label.Text);
                    var position = LabelPosition(tile, size.x, size.y);
                    _decorationLabelLayout.Reserve(position.x - labelLeft, position.y - labelTop, size.x, size.y);
                    ImDrawList.AddText(draw, position, label.Color, label.Text);
                }
                foreach (var (key, label) in _antennaLabels)
                {
                    if (!key.Decoration) continue;
                    ImVec2 size = ImGui.CalcTextSize(label.Text);
                    var position = LabelPosition(_antennaTiles[key], size.x, size.y);
                    if (!_decorationLabelLayout.TryPlace(position.x - labelLeft, position.y - labelTop, size.x, out float x, out float y)) continue;
                    ImDrawList.AddText(draw, WidgetDraw.V2(labelLeft + x, labelTop + y), label.Color, label.Text);
                }
            }
            finally { ImDrawList.PopClipRect(draw); }

            ImDrawList.AddText(draw, countPosition, uint.MaxValue, count);
        }
        finally { ImDrawList.PopClipRect(draw); }

        ImVec2 ToScreen(Vector2 local) => WidgetDraw.V2(start.x + local.X, start.y + local.Y);

        ImVec2 LabelPosition(AntennaTile tile, float width, float height) => WidgetDraw.V2(
            Math.Clamp(start.x + tile.Target.X - width * .5f, start.x + padding,
                Math.Max(start.x + padding, end.x - width - padding)),
            Math.Max(start.y + padding, start.y + tile.Top - height - padding));

        void DrawOutline(ReadOnlySpan<Vector2> outline, Vector2 scale, uint color, float thickness)
        {
            ImVec2 previous = ToScreen(outline[^1] * scale);
            foreach (var point in outline)
            {
                ImVec2 next = ToScreen(point * scale);
                ImDrawList.AddLine(draw, previous, next, color, thickness);
                previous = next;
            }
        }
    }
}
