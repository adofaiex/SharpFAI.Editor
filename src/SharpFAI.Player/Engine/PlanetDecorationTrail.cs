using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine;

internal sealed class PlanetDecorationTrail
{
    private readonly PlanetTrail.History _history = new(128);
    private double _time = double.NaN;
    private Vector2 _position;
    private Vector2 _coordinateScale;
    private double _clockRate = 1;
    private int _timingVersion;
    private string? _relativeTo;

    internal int Frame { get; private set; }

    // The model uses the planet's rendered diameter, independent of the atlas frame dimensions.
    internal static float SizeMultiplier(Matrix4 model, Vector2 units) =>
        Math.Min((model.Row0.Xy * units).Length, (model.Row1.Xy * units).Length) / SpriteRenderer.PlanetDiameter;

    internal ReadOnlySpan<PlanetTrail.Sample> Sample(ImageDecorationTimeline.Item item, ImageDecorationTimeline.Pose pose,
        double time, double lifetime, int frame, Vector2 position, Vector2 coordinateScale, bool timedEmission,
        double playbackRate, ref PlanetTrail.Sample[] samples)
    {
        Frame = frame;
        if (!double.IsFinite(time) || !float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            _history.Clear();
            _time = double.NaN;
            return [];
        }

        double clockRate = timedEmission ? playbackRate : 1;
        double particleTime = time / clockRate;
        bool reset = double.IsNaN(_time) || time < _time || time - _time > lifetime * clockRate || _clockRate != clockRate ||
            _timingVersion != item.TimingVersion || _relativeTo != pose.RelativeTo || _coordinateScale != coordinateScale ||
            item.HasTrailCut(_time, time) || time == _time && Vector2.DistanceSquared(_position, position) >= .25f;
        if (reset)
            _history.Clear();
        if (reset || time > _time)
        {
            _history.Record(position, new Vector4(pose.Tint.Xyz, 1f), particleTime, lifetime,
                preserveHistory: true, timedEmission);
            _time = time;
            _position = position;
            _coordinateScale = coordinateScale;
            _clockRate = clockRate;
            _timingVersion = item.TimingVersion;
            _relativeTo = pose.RelativeTo;
        }

        Vector3? colorOverride = item.PlanetTailTint is { } tail
            ? tail.Xyz
            : item.UsesDefaultPlanetTrailRamp && pose.Tint.Xyz == item.Initial.Tint.Xyz
                ? null
                : pose.Tint.Xyz;
        return _history.Build(particleTime, lifetime, colorOverride, timedEmission, ref samples);
    }
}
