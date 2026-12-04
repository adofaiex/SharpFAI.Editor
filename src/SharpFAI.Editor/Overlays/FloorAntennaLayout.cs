using OpenTK.Mathematics;

namespace SharpFAI.Editor.Overlays;

internal static class FloorAntennaLayout
{
    // A tile with an off-screen center can still have a visible edge. Aim at the visible part.
    public static bool TryLocate(ReadOnlySpan<Vector2> outline, Vector2 viewport, out Vector2 target, out float top)
    {
        target = default;
        top = 0;
        if (outline.Length < 3) return false;
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var point in outline)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return false;
            min = Vector2.ComponentMin(min, point);
            max = Vector2.ComponentMax(max, point);
        }
        if (max.X < 0 || max.Y < 0 || min.X > viewport.X || min.Y > viewport.Y) return false;

        var center = (Vector2.ComponentMax(min, Vector2.Zero) + Vector2.ComponentMin(max, viewport)) * .5f;
        bool inside = false;
        float nearest = float.PositiveInfinity;
        Vector2 a = outline[^1];
        foreach (var b in outline)
        {
            if ((a.Y > center.Y) != (b.Y > center.Y) &&
                center.X < (b.X - a.X) * (center.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;

            var delta = b - a;
            float first = 0, last = 1;
            if (ClipAxis(a.X, delta.X, viewport.X, ref first, ref last) &&
                ClipAxis(a.Y, delta.Y, viewport.Y, ref first, ref last))
            {
                float fraction = delta.LengthSquared > 0 ? Vector2.Dot(center - a, delta) / delta.LengthSquared : first;
                Vector2 closest = a + Math.Clamp(fraction, first, last) * delta;
                float distance = (closest - center).LengthSquared;
                if (distance < nearest)
                {
                    target = closest;
                    nearest = distance;
                }
            }
            a = b;
        }
        if (inside) target = center;
        else if (!float.IsFinite(nearest)) return false;
        top = Math.Max(0, min.Y);
        return true;
    }

    private static bool ClipAxis(float start, float delta, float limit, ref float first, ref float last)
    {
        if (delta == 0) return start >= 0 && start <= limit;
        float a = -start / delta, b = (limit - start) / delta;
        first = Math.Max(first, Math.Min(a, b));
        last = Math.Min(last, Math.Max(a, b));
        return first <= last;
    }
}
