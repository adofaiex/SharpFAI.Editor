using ImGui4NET;
using OpenTK.Mathematics;
using SharpFAI.Editor.Canvas;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Overlays;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;
using SharpFAI.ModApi;
using SharpFAI.Player;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private DecorationKinds _antennaDecorationKinds;
    private Predicate<DecorationKinds>? _antennaDecorationPredicate;
    private string? _antennaCatalogLanguage;
    private ChartAntennaCatalog? _antennaCatalog;
    private readonly ChartAntennaEventCache _chartAntennaEvents = new();
    private readonly Dictionary<int, AntennaLabel> _chartAntennaCaptions = [];
    private readonly Dictionary<int, (DecorationKinds Kind, string? Image, float TransparencyPercent, string Caption)> _chartDecorationCaptions = [];
    private ChartAntennaFilter? _chartAntennaFilter;
    private LevelRenderer.PlaybackTimeline? _chartAntennaTiming;

    private ChartAntennaCatalog GetChartAntennaTypes()
    {
        string language = L.Language.Name;
        if (_antennaCatalog is not null && _antennaCatalogLanguage == language) return _antennaCatalog;
        _antennaCatalogLanguage = language;
        var events = LevelRenderer.EditorTimingActionTypes.Where(EditorDocument.IsAntennaTimingAction).Order(StringComparer.Ordinal)
            .Select(static type => new ChartAntennaType(type, EditorCatalog.Name(type)));
        var decorations = EditorCatalog.DecorationTypes.Select(static type => new ChartAntennaType(type, DecorationTypeName(type)));
        return _antennaCatalog = new(Array.AsReadOnly(events.ToArray()), Array.AsReadOnly(decorations.ToArray()));
    }

    private void PrepareChartAntennas(LevelRenderer renderer, bool scene3D)
    {
        var previous = _chartAntennaFilter;
        _chartAntennaFilter = null;
        _antennaDecorationKinds = DecorationKinds.None;
        if (!_canvasOnly && HasCurrentPlayback && _modUi is { } ui)
        {
            var entries = ui.Host.Entries<Func<ChartAntennaFilter>>(UiHost.Editor);
            foreach (var entry in entries)
            {
                using var lease = entry.Acquire();
                if (lease is null) continue;
                try
                {
                    _chartAntennaFilter = entry.Value();
                    if (_chartAntennaFilter is not null) break;
                }
                catch (Exception error) { entry.Report(error); }
            }
            if (_chartAntennaFilter is { } filter)
            {
                if (_playbackView == PlaybackView.Preview && filter != previous)
                    renderer.RefreshHeldFrameForEditorOverlay();
                if (!scene3D && filter.ShowEvents && filter.EventTypes?.Count != 0)
                    renderer.EditorFloorOutlineFilter = HasSelectedChartEvents;
                _antennaDecorationKinds = SelectedAntennaDecorations(filter);
                if (_antennaDecorationKinds != DecorationKinds.None)
                    renderer.EditorDecorationOutlineFilter = _antennaDecorationPredicate ??= IncludesAntennaDecoration;
            }
            else if (!scene3D && ui.Host.Entries<Func<FloorOverlayFrame, IReadOnlyList<FloorAntenna>>>(UiHost.Editor).Count > 0)
            {
                renderer.EditorFloorOutlineFilter = HasFloorAntennaEvents;
            }
        }
        var timing = _chartAntennaFilter is null ? null : renderer.EditorTiming;
        bool changed = _chartAntennaEvents.Bind(_chartAntennaFilter is null ? null : _document, _chartAntennaFilter, L.Language.Name);
        if (changed || !ReferenceEquals(_chartAntennaTiming, timing)) _chartAntennaCaptions.Clear();
        if (changed) _chartDecorationCaptions.Clear();
        _chartAntennaTiming = timing;
    }

    private bool HasSelectedChartEvents(int floor) => _chartAntennaEvents.Get(floor).Count > 0;

    private const DecorationKinds AntennaObjects = DecorationKinds.Floor | DecorationKinds.Planet | DecorationKinds.PlayerBubble;

    private static DecorationKinds SelectedAntennaDecorations(ChartAntennaFilter filter)
    {
        if (!filter.ShowDecorations) return DecorationKinds.None;
        if (filter.DecorationTypes is not { } types) return DecorationKinds.All;
        DecorationKinds kinds = DecorationKinds.None;
        if (types.Contains("AddDecoration")) kinds |= DecorationKinds.Image;
        if (types.Contains("AddText")) kinds |= DecorationKinds.Text;
        if (types.Contains("AddObject")) kinds |= AntennaObjects;
        if (types.Contains("AddParticle")) kinds |= DecorationKinds.Particle;
        return kinds;
    }

    private bool IncludesAntennaDecoration(DecorationKinds kind) => (_antennaDecorationKinds & kind) != 0;

    private string DecorationAntennaCaption(LevelRenderer.PresentedDecorationOutline outline)
    {
        var (index, kind, _, image, opacity) = outline;
        float percent = MathF.Round((1f - Math.Clamp(opacity, 0f, 1f)) * 100f, 1);
        if (_chartDecorationCaptions.TryGetValue(index, out var entry) && entry.Kind == kind &&
            entry.Image == image && entry.TransparencyPercent == percent) return entry.Caption;
        string name = kind == DecorationKinds.Image && image is { Length: > 0 }
            ? image[(Math.Max(image.LastIndexOf('/'), image.LastIndexOf('\\')) + 1)..]
            : DecorationTypeName(kind switch
            {
                DecorationKinds.Image => "AddDecoration",
                DecorationKinds.Text => "AddText",
                DecorationKinds.Particle => "AddParticle",
                _ => "AddObject",
            });
        string caption = L.IsChinese ? $"{name} · 透明度 {percent:0.#}%" : $"{name} · Transparency {percent:0.#}%";
        if (_chartDecorationCaptions.Count < 32_768 || entry.Caption is not null)
            _chartDecorationCaptions[index] = (kind, image, percent, caption);
        return caption;
    }

    private void DrawChartAntennas(ImDrawList* draw, ImVec2 start, ImVec2 end, LevelRenderer renderer,
        FloorRegion? coverage, SceneViewCamera.Projection? projection)
    {
        Vector2 viewport = new(end.x - start.x, end.y - start.y);
        if (viewport.X <= 0 || viewport.Y <= 0) return;
        _antennaTiles.Clear();
        _antennaLabels.Clear();
        _sceneAntennaPoints.Reset();
        int events = 0, decorations = 0;

        if (_chartAntennaFilter is { ShowEvents: true } filter && filter.EventTypes?.Count != 0)
        {
            if (projection is { } view && coverage is { } region)
            {
                renderer.CollectSceneTiles(region, _playbackView == PlaybackView.Edit ? _floor : renderer.CurrentIndex,
                    VisibleFloorIndex.MinimumFloorCount, _antennaCandidates);
                foreach (int floor in _antennaCandidates)
                    if (HasSelectedChartEvents(floor)) AddSceneFloor(floor, view);
            }
            else
            {
                foreach (var outline in renderer.PresentedFloorOutlines)
                    AddFloor(outline.Floor, outline.NormalizedPoints.Span, viewport, outline.NormalizedPoints);
            }
        }

        if (_antennaDecorationKinds != DecorationKinds.None)
        {
            foreach (var outline in renderer.PresentedDecorationOutlines)
            {
                var key = new AntennaTarget(true, outline.Index);
                if (!IncludesAntennaDecoration(outline.Kind) ||
                    !TryAddAntennaTile(key, outline.NormalizedPoints.Span, viewport, viewport, outline.NormalizedPoints, out _)) continue;
                _antennaLabels.Add(key, new(DecorationAntennaCaption(outline), uint.MaxValue));
                decorations++;
            }
        }
        DrawAntennaHud(draw, start, end, AntennaCountText(events, decorations));

        void AddSceneFloor(int floor, SceneViewCamera.Projection view)
        {
            if (!renderer.TryGetFloorOverlayTile(floor, out var tile, out _)) return;
            var pivot = _sceneCamera.Pivot;
            Vector3 center = new((float)(tile.Center.X - pivot.X), (float)(tile.Center.Y - pivot.Y), (float)-pivot.Z);
            var outline = SceneFloorOutline(tile.Shape);
            Span<Vector2> projected = stackalloc Vector2[outline.Length * 2];
            int count = ProjectSceneFloor(view, tile, center, outline, projected);
            AddFloor(floor, projected[..count], Vector2.One, default);
        }

        void AddFloor(int floor, ReadOnlySpan<Vector2> outline, Vector2 scale, ReadOnlyMemory<Vector2> storage)
        {
            var summary = _chartAntennaEvents.Get(floor);
            var key = new AntennaTarget(false, floor);
            if (summary.Count == 0 || !TryAddAntennaTile(key, outline, scale, viewport, storage, out _)) return;
            events += summary.Count;
            if (!_chartAntennaCaptions.TryGetValue(floor, out var caption))
            {
                caption = FormatChartAntenna(floor, summary, renderer);
                if (_chartAntennaCaptions.Count < 32_768) _chartAntennaCaptions.Add(floor, caption);
            }
            _antennaLabels.Add(key, caption);
        }
    }

    private AntennaLabel FormatChartAntenna(int floor, ChartAntennaEventSummary summary, LevelRenderer renderer)
    {
        string? speed = null;
        if (summary.SetSpeed > 0)
        {
            var bpm = SetSpeedTempo.AntennaBpms(_chartAntennaTiming, floor, _document.Events(floor));
            speed = $"{bpm.Before?.ToString("G9", System.Globalization.CultureInfo.InvariantCulture) ?? "—"} → " +
                $"{bpm.After?.ToString("G9", System.Globalization.CultureInfo.InvariantCulture) ?? "—"} BPM";
            if (summary.SetSpeed > 1) speed += $" ×{summary.SetSpeed}";
        }
        string text = speed is null ? summary.OtherLabels ?? "" :
            summary.OtherLabels is null ? speed : $"{speed} · {summary.OtherLabels}";
        if (summary.Twirl == 0) return new(text, uint.MaxValue);

        bool inner = renderer.FloorOverlaySweepDegrees(floor) < 180d;
        string orbit = inner ? (L.IsChinese ? "内圈" : "Inner") : (L.IsChinese ? "外圈" : "Outer");
        if (summary.Twirl > 1) orbit += $" ×{summary.Twirl}";
        return new(text.Length == 0 ? orbit : $"{text} · {orbit}", uint.MaxValue);
    }
}
