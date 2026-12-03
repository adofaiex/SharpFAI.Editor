using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine;

internal sealed class DecorationOutlineCapture
{
    private readonly record struct Aggregate(int Index, DecorationKinds Kind, Box2 Bounds, float Opacity);

    private readonly Dictionary<int, int> _aggregateSlots = [];
    private readonly List<Aggregate> _aggregates = [];
    private readonly HashSet<int> _outlines = [];
    private readonly Dictionary<int, Box2> _maskBounds = [];
    private List<LevelRenderer.PresentedDecorationOutline> _pending = [];
    private List<LevelRenderer.PresentedDecorationOutline> _presented = [];
    private OutlinePointBuffer _pendingPoints = new();
    private OutlinePointBuffer _presentedPoints = new();

    public Predicate<DecorationKinds>? Filter { get; private set; }
    public IReadOnlyList<LevelRenderer.PresentedDecorationOutline> Presented => _presented;

    public void Begin(Predicate<DecorationKinds> filter)
    {
        Filter = filter;
        _pending.Clear();
        _pendingPoints.Reset();
        _outlines.Clear();
        _aggregateSlots.Clear();
        _aggregates.Clear();
        _maskBounds.Clear();
    }

    public void Publish()
    {
        foreach (var (index, kind, bounds, opacity) in _aggregates)
        {
            if (_outlines.Contains(index)) continue;
            var min = bounds.Min;
            var max = bounds.Max;
            _pending.Add(new(index, kind, _pendingPoints.Copy([min, new(max.X, min.Y), max, new(min.X, max.Y)]),
                Opacity: opacity));
        }
        (_presented, _pending) = (_pending, _presented);
        (_presentedPoints, _pendingPoints) = (_pendingPoints, _presentedPoints);
    }

    public void End() => Filter = null;

    public void ClearPresented() => _presented.Clear();

    public void CollectMask(int texture, in Matrix4 clip, Box2? alpha, Vector2 viewport)
    {
        Span<Vector2> polygon = stackalloc Vector2[10];
        int count = Project(clip, alpha, null, polygon);
        if (count == 0) return;
        var bounds = Bounds(polygon[..count]);
        // Include the shader's edge smoothing and the mask texture's linear sampling margin.
        Vector2 padding = new(2f / viewport.X, 2f / viewport.Y);
        bounds = new(Vector2.ComponentMax(Vector2.Zero, bounds.Min - padding),
            Vector2.ComponentMin(Vector2.One, bounds.Max + padding));
        _maskBounds[texture] = _maskBounds.TryGetValue(texture, out var previous) ? Union(bounds, previous) : bounds;
    }

    public void Collect(int index, DecorationKinds kind, in Matrix4 clip, Box2? alpha, bool aggregate, int insideMask,
        string? image = null, float opacity = 0f)
    {
        Box2? mask = null;
        if (insideMask != 0)
        {
            if (!_maskBounds.TryGetValue(insideMask, out var bounds)) return;
            mask = bounds;
        }
        Span<Vector2> polygon = stackalloc Vector2[10];
        int count = Project(clip, alpha, mask, polygon);
        if (count == 0) return;
        if (!aggregate)
        {
            if (_outlines.Add(index))
                _pending.Add(new(index, kind, _pendingPoints.Copy(polygon[..count]), image, opacity));
            return;
        }

        var aggregateBounds = Bounds(polygon[..count]);
        if (_aggregateSlots.TryGetValue(index, out int slot))
            _aggregates[slot] = new(index, kind, Union(aggregateBounds, _aggregates[slot].Bounds), opacity);
        else
        {
            _aggregateSlots.Add(index, _aggregates.Count);
            _aggregates.Add(new(index, kind, aggregateBounds, opacity));
        }
    }

    private static Box2 Bounds(ReadOnlySpan<Vector2> polygon)
    {
        Vector2 min = polygon[0], max = min;
        foreach (var point in polygon[1..])
        {
            min = Vector2.ComponentMin(min, point);
            max = Vector2.ComponentMax(max, point);
        }
        return new(min, max);
    }

    private static Box2 Union(Box2 a, Box2 b) => new(Vector2.ComponentMin(a.Min, b.Min), Vector2.ComponentMax(a.Max, b.Max));

    private static int Project(in Matrix4 clip, Box2? alpha, Box2? mask, Span<Vector2> output)
    {
        Vector2 min = (alpha?.Min ?? Vector2.Zero) - new Vector2(.5f);
        Vector2 max = (alpha?.Max ?? Vector2.One) - new Vector2(.5f);
        if (min.X >= max.X || min.Y >= max.Y) return 0;
        // Mask bounds are conservative; exact stencil alpha stays on the GPU.
        Vector2 lower = mask?.Min ?? Vector2.Zero, upper = mask?.Max ?? Vector2.One;
        Vector4 limits = new(1f - 2f * lower.X, 2f * upper.X - 1f, 2f * upper.Y - 1f, 1f - 2f * lower.Y);

        // Clip in homogeneous coordinates before dividing by W so perspective quads crossing
        // a view plane retain only the polygon that can contribute to the color frame.
        Span<Vector4> polygon = stackalloc Vector4[10];
        Span<Vector4> scratch = stackalloc Vector4[10];
        polygon[0] = clip.Row3 + clip.Row0 * min.X + clip.Row1 * min.Y;
        polygon[1] = clip.Row3 + clip.Row0 * max.X + clip.Row1 * min.Y;
        polygon[2] = clip.Row3 + clip.Row0 * max.X + clip.Row1 * max.Y;
        polygon[3] = clip.Row3 + clip.Row0 * min.X + clip.Row1 * max.Y;
        int count = 4;
        for (int plane = 0; plane < 6; plane++)
        {
            Vector4 previous = polygon[count - 1];
            float previousDistance = Distance(previous, plane, limits);
            int nextCount = 0;
            for (int i = 0; i < count; i++)
            {
                Vector4 current = polygon[i];
                float distance = Distance(current, plane, limits);
                if ((previousDistance < 0f && distance > 0f) || (previousDistance > 0f && distance < 0f))
                    scratch[nextCount++] = previous + (current - previous) * (previousDistance / (previousDistance - distance));
                if (distance >= 0f)
                    scratch[nextCount++] = current;
                previous = current;
                previousDistance = distance;
            }
            if (nextCount < 3) return 0;
            count = nextCount;
            var swap = polygon;
            polygon = scratch;
            scratch = swap;
        }

        for (int i = 0; i < count; i++)
        {
            Vector4 point = polygon[i];
            if (!(point.W > 0f)) return 0;
            output[i] = new(Math.Clamp((1f + point.X / point.W) * .5f, 0f, 1f),
                Math.Clamp((1f - point.Y / point.W) * .5f, 0f, 1f));
            if (!float.IsFinite(output[i].X) || !float.IsFinite(output[i].Y)) return 0;
        }
        double area = 0;
        for (int i = 1; i < count - 1; i++)
        {
            Vector2 a = output[i] - output[0], b = output[i + 1] - output[0];
            area += (double)a.X * b.Y - (double)a.Y * b.X;
        }
        return area == 0 ? 0 : count;

        static float Distance(Vector4 point, int plane, Vector4 limits) => plane switch
        {
            0 => point.X + limits.X * point.W,
            1 => -point.X + limits.Y * point.W,
            2 => point.Y + limits.Z * point.W,
            3 => -point.Y + limits.W * point.W,
            4 => point.Z + point.W,
            _ => -point.Z + point.W,
        };
    }
}
