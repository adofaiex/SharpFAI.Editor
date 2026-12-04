using SharpFAI.Editor.Chart;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor.Timing;

internal readonly record struct TimelineFloorDragContext(EditorDocument Document, int Version,
    LevelRenderer.PlaybackTimeline Timing, double Duration, EditorBeatClock Clock, EditorTimeSignatures Meters);

internal readonly record struct TimelineFloorRetime(EditorDocument Document, int Version, int Floor,
    double PreviousTime, double OriginalTime, double? NextTime, double Duration, double PreviousBpm, double RestoreBpm)
{
    internal const double TimeTolerance = 1e-7;

    internal double? Snap(double pointerTime, EditorBeatClock clock, EditorTimeSignatures meters)
    {
        const double beatTolerance = 1e-6; // Exclude the adjacent floors, including meter-rounding tolerance.
        double minBeat = Math.Max(clock.BeatAt(0), clock.BeatAt(PreviousTime + TimeTolerance) + beatTolerance);
        double maxBeat = clock.BeatAt(Duration);
        if (NextTime is double next)
            maxBeat = Math.Min(maxBeat, clock.BeatAt(next - TimeTolerance) - beatTolerance);
        if (!double.IsFinite(pointerTime) || !double.IsFinite(minBeat) || !double.IsFinite(maxBeat) ||
            meters.SnapWithin(clock.BeatAt(pointerTime), minBeat, maxBeat) is not double beat)
            return null;
        double target = clock.TimeAt(beat);
        return TryTempoAt(target, out _) ? target : null;
    }

    internal bool TryTempoAt(double target, out double bpm)
    {
        bpm = 0;
        if (!double.IsFinite(target) || target < 0 || target > Duration || target - PreviousTime <= TimeTolerance ||
            (NextTime is double next && next - target <= TimeTolerance) || Math.Abs(target - OriginalTime) <= TimeTolerance)
            return false;

        // With no interior speed changes, all sweep, pause and hold time scales inversely with BPM.
        bpm = PreviousBpm * ((OriginalTime - PreviousTime) / (target - PreviousTime));
        return EditorTimeSignatures.IsValidBpm(bpm);
    }
}
