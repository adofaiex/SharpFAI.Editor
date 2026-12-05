using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine;

public sealed unsafe partial class LevelRenderer
{
    private double TrailTime(double chartTime) => _trail.UseTimedEmission ? chartTime / _pitch : chartTime;

    private void UpdateAutomaticTrail(double time, bool rebuildHistory)
    {
        double lifetime = _trail.ActiveLifetime * (_trail.UseTimedEmission ? _pitch : 1);
        if (lifetime <= 0)
            return;

        double cursor = _trailHistoryTime;
        if (double.IsNaN(cursor) || time < cursor || time - cursor > lifetime)
        {
            _trail.Clear();
            _trailHistoryFloor = -1;
            cursor = Math.Max(rebuildHistory ? 0.0 : _previousPlayTime, time - lifetime);
            RecordAt(FloorAtTime(_entryTimes, cursor), cursor);
        }

        // A frame can cross several tiles, including complete revolutions.
        // Sample each occupied tile interval before handing off to the next planet.
        int floor = _trailHistoryFloor;
        while (cursor < time)
        {
            double boundary = floor + 1 < _entryTimes.Length ? _entryTimes[floor + 1] : double.PositiveInfinity;
            bool crossesFloor = boundary <= time;
            double end = crossesFloor ? Math.BitDecrement(boundary) : time;
            if (end > cursor)
            {
                if (_trail.UseTimedEmission)
                {
                    // Evaluate the orbit at each emission rather than interpolating a chord between rendered frames.
                    double emission = Math.Floor(TrailTime(cursor) * PlanetTrail.EmissionsPerSecond) + 1;
                    for (; ; emission++)
                    {
                        double sampleTime = emission / PlanetTrail.EmissionsPerSecond * _pitch;
                        if (sampleTime >= end) break;
                        if (sampleTime > cursor)
                            RecordAt(floor, sampleTime);
                    }
                }
                else
                {
                    double duration = double.IsPositiveInfinity(boundary) ? LastFloorWindow(floor)
                        : boundary - (floor == 0 ? 0.0 : _entryTimes[floor]);
                    double degrees = duration > 1e-9 ? Math.Abs(_sweepDelta[floor]) * ((end - cursor) / duration) : 0.0;
                    int steps = (int)Math.Clamp(Math.Ceiling(degrees / TrailAngleStepDegrees), 1.0, 48.0);
                    for (int step = 1; step < steps; step++)
                        RecordAt(floor, cursor + (end - cursor) * (step / (double)steps));
                }
                RecordAt(floor, end);
            }

            if (!crossesFloor)
                break;

            cursor = Math.Max(cursor, boundary);
            // Co-timed midspins have no interval to sample, but the successor has the resolved roles.
            do { floor++; }
            while (floor + 1 < _entryTimes.Length && _entryTimes[floor + 1] <= cursor);
            RecordAt(floor, cursor);
        }
        _trailHistoryTime = time;

        void RecordAt(int index, double sampleTime)
        {
            PlanetPose pose = EvaluatePlanetPose(index, sampleTime, manual: false);
            RecordTrailPose(index, pose.Pivot, pose.Orbit, pose.Third, sampleTime,
                ref _trailHistoryFloor, preserveHistory: true);
        }
    }

    private void RecordTrailPose(int floor, Vector2 pivot, Vector2 orbit, Vector2 third, double time,
        ref int previousFloor, bool preserveHistory)
    {
        PlanetTrackFloor track = _planetTrack[floor];
        if (previousFloor != floor && (uint)previousFloor < (uint)_planetTrack.Length)
        {
            int joined = ActivePlanets(track) & ~ActivePlanets(_planetTrack[previousFloor]);
            for (int id = 0; id < 3; id++)
                if ((joined & (1 << id)) != 0)
                    _trail.ResetPlanet(id);
        }

        double trailTime = TrailTime(time);
        _trail.RecordPlanet(track.Pivot, pivot, PlanetTint(track.Pivot), trailTime, preserveHistory);
        _trail.RecordPlanet(track.Orbit, orbit, PlanetTint(track.Orbit), trailTime, preserveHistory);
        if (track.Count == 3)
            _trail.RecordPlanet(track.Third, third, PlanetTint(track.Third), trailTime, preserveHistory);
        previousFloor = floor;
    }

    private static int ActivePlanets(PlanetTrackFloor track) =>
        (1 << track.Pivot) | (1 << track.Orbit) | (track.Count == 3 ? 1 << track.Third : 0);
}
