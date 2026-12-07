namespace SharpFAI.Editor.Presentation;

internal static class UiMotion
{
    internal static float Approach(float current, float target, float deltaTime, float speed = 18)
    {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0) return current;
        float value = target + (current - target) * MathF.Exp(-speed * Math.Min(deltaTime, .1f));
        return MathF.Abs(value - target) < .001f ? target : value;
    }
}

internal sealed class GlassSurfaceMotion
{
    private int _lastFrame = -2;
    internal float Visibility { get; private set; }
    internal float Hover { get; private set; }

    internal void Update(int frame, bool hovered, float deltaTime)
    {
        if (frame == _lastFrame) return;
        if (frame != _lastFrame + 1) Visibility = Hover = 0;
        _lastFrame = frame;
        Visibility = UiMotion.Approach(Visibility, 1, deltaTime, 24);
        Hover = UiMotion.Approach(Hover, hovered ? 1 : 0, deltaTime);
    }
}
