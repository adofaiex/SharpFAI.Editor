using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine;

public sealed unsafe partial class LevelRenderer
{
    private readonly Vector2[] _smoothTrailArcScratch = new Vector2[47];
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
        if (_trail.UseTimedEmission)
        {
            // Only emission instants survive the time-based resampler. Evaluating both sides
            // of every tile boundary can otherwise cost thousands of poses per frame at high BPM.
            double emission = Math.Floor(TrailTime(cursor) * PlanetTrail.EmissionsPerSecond) + 1;
            for (; ; emission++)
            {
                double sampleTime = emission / PlanetTrail.EmissionsPerSecond * _pitch;
                if (sampleTime >= time) break;
                if (sampleTime <= cursor) continue;
                AdvanceTo(sampleTime);
                RecordAt(floor, sampleTime);
            }
            AdvanceTo(time);
            RecordAt(floor, time);
            _trailHistoryTime = time;
            return;
        }

        while (cursor < time)
        {
            double boundary = floor + 1 < _entryTimes.Length ? _entryTimes[floor + 1] : double.PositiveInfinity;
            bool crossesFloor = boundary <= time;
            double end = crossesFloor ? Math.BitDecrement(boundary) : time;
            if (end > cursor)
            {
                double duration = double.IsPositiveInfinity(boundary) ? LastFloorWindow(floor)
                    : boundary - (floor == 0 ? 0.0 : _entryTimes[floor]);
                double degrees = duration > 1e-9 ? Math.Abs(_sweepDelta[floor]) * ((end - cursor) / duration) : 0.0;
                int steps = (int)Math.Clamp(Math.Ceiling(degrees / TrailAngleStepDegrees), 1.0, 48.0);
                if (!RecordStaticSmoothArc(floor, cursor, end, steps))
                {
                    for (int step = 1; step < steps; step++)
                        RecordAt(floor, cursor + (end - cursor) * (step / (double)steps));
                    RecordAt(floor, end);
                }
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

        void AdvanceTo(double sampleTime)
        {
            while (floor + 1 < _entryTimes.Length && _entryTimes[floor + 1] <= sampleTime)
            {
                double boundary = _entryTimes[floor + 1];
                int previous = floor;
                do { floor++; }
                while (floor + 1 < _entryTimes.Length && _entryTimes[floor + 1] <= boundary);
                // A third planet may leave and rejoin between emissions. Preserve its reset
                // and birth time, including when co-timed midspins resolve to another role.
                if ((ActivePlanets(_planetTrack[floor]) & ~ActivePlanets(_planetTrack[previous])) != 0)
                    RecordAt(floor, boundary);
                else
                    _trailHistoryFloor = floor;
            }
        }

        void RecordAt(int index, double sampleTime)
        {
            PlanetPose pose = EvaluatePlanetPose(index, sampleTime, manual: false);
            RecordTrailPose(index, pose.Pivot, pose.Orbit, pose.Third, sampleTime,
                ref _trailHistoryFloor, preserveHistory: true);
        }
    }

    private bool RecordStaticSmoothArc(int floor, double start, double end, int steps)
    {
        if (steps < 2 || floor <= 0 || floor + 1 >= _entryTimes.Length ||
            start != _entryTimes[floor] || end != Math.BitDecrement(_entryTimes[floor + 1])) return false;
        PlanetTrackFloor track = _planetTrack[floor];
        if (_imageDecorations?.FreeRoam?.AtFloor(floor) is not null || track.Count != 2 || track.HasHold || track.Radius != _planetTrack[floor + 1].Radius ||
            _pauseAngles?.ContainsKey(floor) == true ||
            _runtimeTrackActive && (_settings.PlanetEase != SharpFAI.Serialization.EventEnums.Ease.Linear ||
                _sceneEffects?.PlanetRotation(floor) is not null)) return false;
        Vector2 offset = default;
        float rotation = 0;
        if (_runtimeTrackActive && _trackRuntime is { } runtime &&
            !runtime.TryGetStaticPlanetMotion(floor, end, out offset, out rotation)) return false;

        // Use the evaluator's absolute angles and rounded sample times. Rotating
        // approximate unit-arc templates accumulates resampling drift in
        // very long histories, even when individual vertices are almost identical.
        double duration = _entryTimes[floor + 1] - start;
        float degrees = MathHelper.RadiansToDegrees(rotation);
        float radius = track.Radius * TileSpacing;
        for (int step = 1; step < steps; step++)
        {
            double sampleTime = start + (end - start) * (step / (double)steps);
            double progress = (sampleTime - start) / duration;
            _smoothTrailArcScratch[step - 1] = PlanetTrackFloor.Direction(
                _sweepStart[floor] + _sweepDelta[floor] * progress + degrees) * radius;
        }
        var position = _floors[floor].position;
        Vector2 center = new Vector2(position.X, position.Y) + offset;
        _trail.RecordOrbitArc(track.Orbit, center, _smoothTrailArcScratch.AsSpan(0, steps - 1), start, end);
        // The same static anchor also applies to the endpoint. Avoid evaluating
        // the unused third planet and looking up the anchor and ease again.
        Vector2 orbit = center + PlanetTrackFloor.Direction(
            _sweepStart[floor] + _sweepDelta[floor] * ((end - start) / duration) + degrees) * radius;
        _trail.RecordPlanet(track.Pivot, center, PlanetTint(track.Pivot), end, preserveHistory: true);
        _trail.RecordPlanet(track.Orbit, orbit, PlanetTint(track.Orbit), end, preserveHistory: true);
        if (_runtimeTrackActive) _trackRuntime?.Advance(end);
        return true;
    }

    private void RecordTrailPose(int floor, Vector2 pivot, Vector2 orbit, Vector2 third, double time,
        ref int previousFloor, bool preserveHistory)
    {
        PlanetTrackFloor track = PlanetRoles(floor);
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
