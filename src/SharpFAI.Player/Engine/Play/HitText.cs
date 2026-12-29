using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine.Play;

internal readonly record struct HitText(HitMargin Margin, Vector2 Position, double Start)
{
    internal const double Lifetime = 1.2;

    internal static bool Visible(HitMargin margin) => margin is not (HitMargin.Perfect or HitMargin.Auto);

    internal float OpacityAt(double now)
    {
        float remaining = (float)Math.Clamp((Lifetime - (now - Start)) / .7, 0, 1);
        return remaining * remaining;
    }

    internal float ScaleAt(double now)
    {
        float t = (float)Math.Clamp((now - Start) / .15, 0, 1);
        return 1 + .3f * (1 - t) * MathF.Sin(t * MathF.Tau);
    }
}

// Visual feedback only. Statistics, chart effects and mod callbacks still receive every judgment.
internal sealed class HitTextBuffer
{
    internal const int Capacity = 32;
    private readonly HitText[] _items = new HitText[Capacity];
    private int _first;
    internal int Count { get; private set; }
    internal HitText this[int index] => _items[(_first + index) % Capacity];

    internal void Add(HitText text)
    {
        Expire(text.Start);
        // Identical labels drawn over one another in this frame need just one slot.
        for (int i = Count - 1; i >= 0; i--)
        {
            var existing = this[i];
            if (existing.Start != text.Start) break;
            if (existing.Margin == text.Margin && existing.Position == text.Position) return;
        }
        _items[(_first + Count) % Capacity] = text;
        if (Count < Capacity) Count++;
        else _first = (_first + 1) % Capacity;
    }

    internal void Expire(double now)
    {
        while (Count > 0 && now - _items[_first].Start >= HitText.Lifetime)
        {
            _first = (_first + 1) % Capacity;
            Count--;
        }
    }

    internal void Clear() => _first = Count = 0;
}
