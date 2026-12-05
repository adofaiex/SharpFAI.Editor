namespace SharpFAI.Editor.FreqTrack;

internal readonly record struct FreqTrackMarker(int Floor, double Beat);

internal readonly record struct FreqTrackGlideResult(
    IReadOnlyList<double> Angles,
    IReadOnlyList<FreqTrackMarker> Markers,
    double EndBeat,
    double LastTileBpmScale);

internal static class FreqTrackLogic
{
    internal static readonly string[] EaseNames =
    [
        "Linear", "InSine", "OutSine", "InOutSine", "InQuad", "OutQuad", "InOutQuad",
        "InCubic", "OutCubic", "InOutCubic", "InQuart", "OutQuart", "InOutQuart",
        "InQuint", "OutQuint", "InOutQuint", "InExpo", "OutExpo", "InOutExpo",
        "InCirc", "OutCirc", "InOutCirc", "InBack", "OutBack", "InOutBack",
        "InElastic", "OutElastic", "InOutElastic", "InBounce", "OutBounce"
    ];

    internal static double NormalizeAngle(double angle) => (angle % 360 + 360) % 360;

    internal static double TileBeats(double entry, double exit)
    {
        double delta = exit - entry;
        return ((180 - delta) % 360 + 360) % 360 / 180;
    }

    internal static double Ease(double t, int type)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return type switch
        {
            0 => t,
            1 => 1 - Math.Cos(t * Math.PI / 2),
            2 => Math.Sin(t * Math.PI / 2),
            3 => -(Math.Cos(Math.PI * t) - 1) / 2,
            4 => t * t,
            5 => t * (2 - t),
            6 => t < .5 ? 2 * t * t : -1 + (4 - 2 * t) * t,
            7 => t * t * t,
            8 => (t - 1) * (t - 1) * (t - 1) + 1,
            9 => t < .5 ? 4 * t * t * t : (t - 1) * (2 * t - 2) * (2 * t - 2) + 1,
            10 => t * t * t * t,
            11 => 1 - (t - 1) * (t - 1) * (t - 1) * (t - 1),
            12 => t < .5
                ? 8 * t * t * t * t
                : 1 - 8 * (t - 1) * (t - 1) * (t - 1) * (t - 1),
            13 => t * t * t * t * t,
            14 => 1 + (t - 1) * (t - 1) * (t - 1) * (t - 1) * (t - 1),
            15 => t < .5
                ? 16 * t * t * t * t * t
                : 1 + 16 * (t - 1) * (t - 1) * (t - 1) * (t - 1) * (t - 1),
            16 => Math.Pow(2, 10 * t - 10),
            17 => 1 - Math.Pow(2, -10 * t),
            18 => t < .5
                ? Math.Pow(2, 20 * t - 10) / 2
                : (2 - Math.Pow(2, -20 * t + 10)) / 2,
            19 => 1 - Math.Sqrt(1 - t * t),
            20 => Math.Sqrt(1 - (t - 1) * (t - 1)),
            21 => t < .5
                ? (1 - Math.Sqrt(1 - 4 * t * t)) / 2
                : (Math.Sqrt(1 - (2 * t - 3) * (2 * t - 3)) + 1) / 2,
            22 => 2.70158 * t * t * t - 1.70158 * t * t,
            23 => 1 + 2.70158 * (t - 1) * (t - 1) * (t - 1) + 1.70158 * (t - 1) * (t - 1),
            24 => t < .5
                ? Math.Pow(2 * t, 2) * (7.189819 * t - 2.5949095) / 2
                : (Math.Pow(2 * t - 2, 2) * (3.5949095 * (2 * t - 2) + 2.5949095) + 2) / 2,
            25 => -Math.Pow(2, 10 * t - 10) * Math.Sin((t * 10 - 10.75) * (Math.PI * 2 / 3)),
            26 => Math.Pow(2, -10 * t) * Math.Sin((t * 10 - .75) * (Math.PI * 2 / 3)) + 1,
            27 => t < .5
                ? -Math.Pow(2, 20 * t - 10) * Math.Sin((20 * t - 11.125) * (Math.PI * 4 / 9)) / 2
                : Math.Pow(2, -20 * t + 10) * Math.Sin((20 * t - 11.125) * (Math.PI * 4 / 9)) / 2 + 1,
            28 => 1 - OutBounce(1 - t),
            29 => OutBounce(t),
            _ => t
        };
    }

    internal static IReadOnlyList<double> AddSegmentsAsFloor(double angle, int count,
        double angleOffset = 0, int markerEveryTiles = 0)
    {
        List<double> result = [];
        double current = angleOffset;
        if (markerEveryTiles <= 0)
        {
            for (int i = 1; i < count; i++)
            {
                current += angle;
                result.Add(current);
            }
            return result;
        }

        double beats = TileBeats(0, angle);
        int nextMarker = markerEveryTiles;
        for (int i = 1; i < count; i++)
        {
            current += angle;
            if (i != nextMarker)
            {
                result.Add(current);
                continue;
            }

            int? landing = null;
            int replace = 0;
            for (int back = 0; back < markerEveryTiles - 1; back++)
            {
                double exit = NormalizeAngle(current - back * angle);
                double entry = exit - angle;
                int target = exit <= 180 ? 180 : 0;
                if (TryExact(entry, exit, beats, target, out _))
                    landing = target;
                else if (TryExact(entry, exit, beats, 180 - target, out _))
                    landing = 180 - target;
                if (landing.HasValue)
                {
                    replace = back;
                    break;
                }
            }

            if (!landing.HasValue)
            {
                nextMarker++;
                result.Add(current);
                continue;
            }

            if (replace > 0)
                result.RemoveRange(result.Count - replace, replace);
            current -= replace * angle + 180;
            result.Add(landing.Value);
            result.Add(current);
            nextMarker += markerEveryTiles;
        }
        return result;
    }

    internal static IReadOnlyList<double> AddSegmentsAsFloorBeatGrid(double angle, int count,
        double angleOffset = 0, double intervalBeats = 8, List<FreqTrackMarker>? markers = null)
    {
        List<double> result = [];
        double current = NormalizeAngle(angleOffset);
        double beats = 0;
        double nextGrid = intervalBeats;
        double segmentBeats = 0;
        int tilesSinceGrid = 0;
        for (int i = 1; i < count; i++)
        {
            double entry = current;
            double next = NormalizeAngle(current + angle);
            double tileBeats = TileBeats(entry, next);
            if (intervalBeats <= 0 || beats + tileBeats < nextGrid - 1e-9)
            {
                result.Add(next);
                current = next;
                beats += tileBeats;
                tilesSinceGrid++;
                continue;
            }

            double closest = double.MaxValue;
            int target = -1;
            double landing = 0;
            foreach (int candidate in (ReadOnlySpan<int>)[180, 0])
            {
                if (!TryExact(entry, next, tileBeats, candidate, out double exact)) continue;
                double candidateBeat = segmentBeats + tilesSinceGrid * tileBeats + TileBeats(entry, candidate);
                double error = Math.Abs(candidateBeat - intervalBeats);
                if (error >= closest) continue;
                closest = error;
                target = candidate;
                landing = exact;
            }

            if (target < 0)
            {
                result.Add(next);
                current = next;
                beats += tileBeats;
                nextGrid += intervalBeats;
                tilesSinceGrid++;
                continue;
            }

            markers?.Add(new(result.Count + 1, beats + TileBeats(entry, target)));
            result.Add(target);
            current = landing;
            result.Add(current);
            segmentBeats = TileBeats(target, landing);
            tilesSinceGrid = 0;
            beats += tileBeats;
            nextGrid += intervalBeats;
        }
        return result;
    }

    internal static IReadOnlyList<double> GenerateNoiseSegment(double angle, int count,
        double angleOffset = 0, Random? random = null)
    {
        random ??= Random.Shared;
        List<double> result = [];
        double current = angleOffset;
        for (int i = 1; i < count; i++)
        {
            current = NormalizeAngle(current + angle + random.NextDouble() * 50 - 25);
            result.Add(current);
        }
        return result;
    }

    internal static FreqTrackGlideResult AddSegmentsAsFloorGlide(double startHz, double endHz,
        double durationSeconds, double hzFormBpm, double bpmFactor, bool outerLoop, double angleOffset,
        double intervalBeats, double targetBeats, int targetCount, int easeType, double startBeat,
        double endAngle = double.NaN)
    {
        List<double> result = [];
        List<FreqTrackMarker> markers = [];
        double current = NormalizeAngle(angleOffset);
        double cents = 1200 * Math.Log(endHz / startHz, 2);
        double lastTileBpmScale = 1;
        int subdivisions = 1;
        if (intervalBeats > 0)
        {
            double lowHz = Math.Min(startHz, endHz);
            double lowAngle = outerLoop
                ? 180 - 360 * hzFormBpm * bpmFactor / lowHz
                : 180 - 180 * hzFormBpm * bpmFactor / lowHz;
            double lowBeats = TileBeats(0, NormalizeAngle(lowAngle));
            subdivisions = Math.Clamp((int)Math.Ceiling(lowBeats / intervalBeats), 1, 64);
        }

        double elapsed = 0;
        double beat = startBeat;
        double nextMarkerBeat = intervalBeats > 0 && startBeat > 0
            ? (Math.Floor(startBeat / intervalBeats - 1e-9) + 1) * intervalBeats
            : intervalBeats;
        int skipped = 0;
        bool hasTargetBeats = targetBeats > 0;
        bool hasTargetCount = targetCount > 0;
        double endBeat = startBeat;
        int iterations = 0;
        while (iterations++ < 200_000 && elapsed < durationSeconds)
        {
            double segmentBeat = beat - startBeat;
            if ((hasTargetBeats && segmentBeat >= targetBeats - 1e-9) ||
                (hasTargetCount && result.Count >= targetCount) || result.Count >= 300_000)
                break;

            double progress = hasTargetBeats
                ? Math.Min(segmentBeat / targetBeats, 1)
                : hasTargetCount
                    ? Math.Min((double)result.Count / targetCount, 1)
                    : durationSeconds > 0 ? elapsed / durationSeconds : 0;
            progress = Math.Max(progress, .0001);
            double hz = easeType >= 0
                ? startHz + (endHz - startHz) * Ease(progress, easeType)
                : startHz * Math.Pow(2, cents * progress / 1200);
            double segmentAngle = outerLoop
                ? 180 - 360 * hzFormBpm * bpmFactor / hz
                : 180 - 180 * hzFormBpm * bpmFactor / hz;
            double stepAngle = 180 - (180 - segmentAngle) / subdivisions;
            double stepDuration = 1 / hz / subdivisions;
            for (int i = 0; i < subdivisions; i++)
            {
                double entry = current;
                double next = NormalizeAngle(current + stepAngle);
                double tileBeats = TileBeats(entry, next);
                if (tileBeats < 1e-9)
                {
                    elapsed += stepDuration;
                    if (++skipped > 512)
                        return new(result, markers, beat, lastTileBpmScale);
                    continue;
                }
                skipped = 0;

                if (hasTargetBeats && beat + tileBeats > startBeat + targetBeats + 1e-9)
                {
                    double remaining = startBeat + targetBeats - beat;
                    bool finished = false;
                    if (!double.IsNaN(endAngle) && remaining > .02)
                    {
                        double exactEnd = NormalizeAngle(endAngle);
                        double exactBeats = TileBeats(entry, exactEnd);
                        if (exactBeats > 1e-6)
                        {
                            result.Add(exactEnd);
                            current = exactEnd;
                            lastTileBpmScale = exactBeats / remaining;
                            finished = true;
                        }
                    }
                    if (!finished && intervalBeats > 0 && beat + tileBeats >= nextMarkerBeat - 1e-9)
                    {
                        double beforeMarker = nextMarkerBeat - beat;
                        double afterMarker = remaining - beforeMarker;
                        if (beforeMarker > 1e-5 && afterMarker > 1e-5)
                        {
                            double markerAngle = NormalizeAngle(entry + 180 - beforeMarker * 180);
                            double landing = NormalizeAngle(markerAngle + 180 - afterMarker * 180);
                            markers.Add(new(result.Count + 1, beat + beforeMarker));
                            result.Add(markerAngle);
                            current = landing;
                            result.Add(current);
                            finished = true;
                        }
                    }
                    if (!finished && remaining > 1e-5)
                    {
                        double landing = NormalizeAngle(entry + 180 - remaining * 180);
                        result.Add(landing);
                        current = landing;
                    }
                    return new(result, markers, startBeat + targetBeats, lastTileBpmScale);
                }

                if (intervalBeats > 0 && beat + tileBeats >= nextMarkerBeat - 1e-9)
                {
                    double beforeMarker = nextMarkerBeat - beat;
                    double afterMarker = tileBeats - beforeMarker;
                    if (beforeMarker > 1e-5 && afterMarker > 1e-5)
                    {
                        double markerAngle = NormalizeAngle(entry + 180 - beforeMarker * 180);
                        double landing = NormalizeAngle(markerAngle + 180 - afterMarker * 180);
                        markers.Add(new(result.Count + 1, beat + beforeMarker));
                        result.Add(markerAngle);
                        current = landing;
                        result.Add(current);
                        beat += tileBeats;
                        nextMarkerBeat += intervalBeats;
                        elapsed += stepDuration;
                    }
                    else
                    {
                        result.Add(next);
                        current = next;
                        beat += tileBeats;
                        nextMarkerBeat += intervalBeats;
                        elapsed += stepDuration;
                    }
                }
                else
                {
                    result.Add(next);
                    current = next;
                    beat += tileBeats;
                    elapsed += stepDuration;
                }
            }
        }
        endBeat = beat;
        return new(result, markers, endBeat, lastTileBpmScale);
    }

    private static double OutBounce(double t)
    {
        if (t < .36363636363636365) return 7.5625 * t * t;
        if (t < .7272727272727273)
        {
            t -= .5454545454545454;
            return 7.5625 * t * t + .75;
        }
        if (t < .9090909090909091)
        {
            t -= .8181818181818182;
            return 7.5625 * t * t + .9375;
        }
        t -= 21.0 / 22;
        return 7.5625 * t * t + 63.0 / 64;
    }

    private static bool TryExact(double entry, double exit, double tileBeats, int target, out double landing)
    {
        double first = TileBeats(entry, target);
        double second = TileBeats(target, NormalizeAngle(exit - 180));
        if (first >= 1e-5 && second >= 1e-5 && Math.Abs(first + second - tileBeats) < 1e-9)
        {
            landing = NormalizeAngle(exit - 180);
            return true;
        }
        landing = 0;
        return false;
    }
}
