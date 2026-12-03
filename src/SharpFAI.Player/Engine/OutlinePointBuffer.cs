using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine;

// Slices remain valid until the next reset and capture.
internal sealed class OutlinePointBuffer
{
    private Vector2[] _points = [];
    private int _used;

    public void Reset() => _used = 0;

    public Memory<Vector2> Reserve(int count)
    {
        int end = checked(_used + count);
        if (end > _points.Length)
            Array.Resize(ref _points, Math.Max(end, Math.Max(256, _points.Length * 2)));
        var slice = _points.AsMemory(_used, count);
        _used = end;
        return slice;
    }

    public ReadOnlyMemory<Vector2> Copy(ReadOnlySpan<Vector2> points)
    {
        var slice = Reserve(points.Length);
        points.CopyTo(slice.Span);
        return slice;
    }
}
