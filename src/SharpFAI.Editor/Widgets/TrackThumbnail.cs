using ImGui4NET;
using Newtonsoft.Json.Linq;
using OpenTK.Mathematics;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using Thrust.Scene;
using static SharpFAI.Editor.Widgets.WidgetDraw;

namespace SharpFAI.Editor.Widgets;

internal sealed unsafe class TrackThumbnail : IDisposable
{
    private readonly TrackPreviewRenderer.Image _image = new();
    private readonly Camera2D _camera = new();
    private EditorDocument.TileClipboard? _track;
    private bool _includeEvents;
    private TrackPreviewPath? _path;
    private Marker[] _markers = [];
    private float _fitZoom;
    private readonly HashSet<(int X, int Y)> _occupied = [];

    internal readonly record struct Marker(int Floor, string[] Types);

    internal static Marker[] Markers(EditorDocument.TileClipboard track, bool includeEvents)
    {
        IEnumerable<(int Floor, string Type)> Items()
        {
            if (includeEvents)
            {
                foreach (var item in track.Actions)
                    if (EditorDocument.IsActiveFloorEvent(item))
                        yield return (EditorDocument.Floor(item), EditorDocument.Type(item));
                foreach (var item in track.ModEvents)
                    if (item["anchor"] is JObject anchor && EditorDocument.IsActiveFloorEvent(item))
                        yield return (EditorDocument.Floor(anchor), item["type"]?.ToString() ?? "Mod");
            }
            foreach (var item in track.Decorations)
                if (EditorDocument.IsActiveFloorEvent(item))
                    yield return (EditorDocument.Floor(item), EditorDocument.Type(item));
        }
        return Items().GroupBy(item => item.Floor)
            .Select(group => new Marker(group.Key, group.Select(item => item.Type).ToArray()))
            .OrderByDescending(marker => marker.Floor).ToArray();
    }

    public void Draw(TrackPreviewRenderer renderer, EventPaletteIcons icons, EditorDocument.TileClipboard track,
        float height, bool includeEvents = true)
    {
        bool changed = !ReferenceEquals(_track, track);
        if (changed || _path is null)
        {
            _path = new TrackPreviewPath(track.Angles);
            _fitZoom = 0;
        }
        if (changed || _includeEvents != includeEvents)
        {
            _track = track;
            _includeEvents = includeEvents;
            _markers = Markers(track, includeEvents);
        }
        var origin = ImGui.GetCursorScreenPos();
        float width = Math.Max(1, ImGui.GetContentRegionAvail().x);
        ImGui.InvisibleButton("##track-preview", V2(width, height));
        if (ImGui.IsItemVisible() == 0) return;
        var end = V2(origin.x + width, origin.y + height);
        var draw = ImGui.GetWindowDrawList();
        ImDrawList.AddRectFilled(draw, origin, end, ThemeColor(ImGuiCol.ImGuiCol_FrameBg), 5, 0);
        int w = Math.Clamp((int)(width * 2), 1, 4096), h = Math.Clamp((int)(height * 2), 1, 4096);
        float sx = width / w, sy = height / h;
        bool hovered = ImGui.IsItemHovered(0) != 0;
        var io = ImGui.GetIO();
        var mouse = io->MousePos;
        if (_fitZoom == 0 || _camera.ViewportWidth != w || _camera.ViewportHeight != h ||
            hovered && ImGui.IsMouseDoubleClicked(0) != 0)
        {
            _camera.ViewportWidth = w;
            _camera.ViewportHeight = h;
            _camera.FrameWorldRect(_path.Min, _path.Max, 1.06f);
            _fitZoom = _camera.Zoom;
        }
        if (hovered && io->MouseWheel != 0)
        {
            _camera.ZoomAt(new((mouse.x - origin.x) / sx, (mouse.y - origin.y) / sy), MathF.Pow(1.3f, io->MouseWheel));
            if (_camera.Zoom <= _fitZoom) _camera.FrameWorldRect(_path.Min, _path.Max, 1.06f);
        }
        if (_camera.Zoom > _fitZoom && ImGui.IsItemActive() != 0 && ImGui.IsMouseDragging(0) != 0)
            _camera.PanPixels(new(io->MouseDelta.x / sx, io->MouseDelta.y / sy));
        renderer.Draw(_image, _path, _camera, Vector2.Zero, origin, end);

        if (_markers.Length == 0) return;
        float spacing = _path.Spacing * _camera.Zoom * Math.Min(sx, sy);
        float side = Math.Clamp(spacing * .53f, .65f * ImGui.GetFontSize(), 1.65f * ImGui.GetFontSize());
        _occupied.Clear();
        Marker? hit = null;
        ImDrawList.PushClipRect(draw, origin, end, 1);
        foreach (var marker in _markers)
        {
            var pixel = _camera.WorldToScreen(_path.Center(marker.Floor));
            float x = origin.x + pixel.X * sx, y = origin.y + pixel.Y * sy;
            if (x + side < origin.x || x - side > end.x || y + side < origin.y || y - side > end.y) continue;
            // Only draw one marker per icon-sized cell when the overview is very dense.
            if (spacing < side && !_occupied.Add(((int)(pixel.X * sx / side), (int)(pixel.Y * sy / side)))) continue;
            int count = Math.Min(marker.Types.Length, Math.Clamp((int)(spacing * .88f / side), 1, 3));
            float half = side * .5f;
            float left = x - half * count;
            ImDrawList.AddRectFilled(draw, V2(left, y - half), V2(x + half * count, y + half),
                U32(21, 28, 42, 234), side * .28f, 0);
            for (int i = 0; i < count; i++)
            {
                var center = V2(left + side * (i + .5f), y);
                if (icons.Get(marker.Types[i]) is { } icon)
                {
                    float scale = side * .39f / Math.Max(icon.Width, icon.Height);
                    float dx = icon.Width * scale, dy = icon.Height * scale;
                    ImDrawList.AddImage(draw, new ImTextureRef { _TexID = (uint)icon.Texture },
                        V2(center.x - dx, y - dy), V2(center.x + dx, y + dy), default, V2(1, 1), uint.MaxValue);
                }
                else ImDrawList.AddCircleFilled(draw, center, side * .21f, U32(125, 210, 255));
            }
            if (marker.Types.Length > count)
                ImDrawList.AddCircleFilled(draw, V2(x + half * count - side * .08f, y - half + side * .08f),
                    side * .13f, U32(255, 195, 86));
            if (hovered && Math.Abs(mouse.x - x) <= half * count && Math.Abs(mouse.y - y) <= half)
                hit = marker;
        }
        ImDrawList.PopClipRect(draw);
        if (hit is { } selected)
            ItemTooltip($"#{selected.Floor + 1}  " + string.Join(" · ", selected.Types.Select(EditorCatalog.Name)));
    }

    public void Dispose()
    {
        _image.Dispose();
        _track = null;
        _path = null;
        _markers = [];
    }
}
