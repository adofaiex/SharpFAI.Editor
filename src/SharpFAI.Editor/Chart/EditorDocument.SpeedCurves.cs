using Newtonsoft.Json.Linq;
using SharpFAI.Util;
using SharpFAI.Editor.FreqTrack;

namespace SharpFAI.Editor.Chart;

internal sealed record SpeedPoint(double Time, double Bpm, double Bend = 0)
{
    internal double Interpolate(SpeedPoint next, double t) =>
        Bpm + (next.Bpm - Bpm) * (t + Bend * t * (1 - t));
}

internal sealed record SpeedCurve(int First, int Last, List<SpeedPoint> Points)
{
    internal SpeedCurveMode Mode { get; init; }
    internal double BeatStep { get; init; } = 1;
    internal int Ease { get; init; }
    internal string Id { get; init; } = "";

    internal bool Valid => Points.Count >= 2 && Points[0].Time == 0 && Points[^1].Time == 1 &&
        Enum.IsDefined(Mode) && double.IsFinite(BeatStep) && BeatStep > 0 &&
        Ease >= 0 && Ease < FreqTrackLogic.EaseNames.Length &&
        Points.All(p => p.Bpm is >= .001 and <= 1000000 && p.Bend is >= -1 and <= 1) &&
        Points.Zip(Points.Skip(1)).All(pair => pair.First.Time < pair.Second.Time);

    // Integral of each quadratic segment over normalized time.
    internal double AverageBpm => Points.Zip(Points.Skip(1), (a, b) =>
        (b.Time - a.Time) * ((a.Bpm + b.Bpm) / 2 + (b.Bpm - a.Bpm) * a.Bend / 6)).Sum();

    internal double Evaluate(double progress)
    {
        int index = Points.FindIndex(p => p.Time > progress);
        if (index < 0) return Points[^1].Bpm;
        var a = Points[Math.Max(0, index - 1)];
        var b = Points[index];
        double t = Math.Clamp((progress - a.Time) / (b.Time - a.Time), 0, 1);
        if (Mode == SpeedCurveMode.Tiles)
            t = FreqTrackLogic.Ease(t, Ease);
        return Math.Clamp(a.Interpolate(b, t), .001, 1000000);
    }

    internal JObject Json() => new()
    {
        ["first"] = First, ["last"] = Last, ["id"] = Id,
        ["mode"] = Mode.ToString(), ["beatStep"] = BeatStep,
        ["ease"] = FreqTrackLogic.EaseNames[Ease],
        ["points"] = new JArray(Points.Select(p => new JObject
        {
            ["time"] = p.Time, ["bpm"] = p.Bpm, ["bend"] = p.Bend
        }))
    };
}

internal enum SpeedCurveMode { Milliseconds, Beats, Tiles }

internal sealed partial class EditorDocument
{
    private JArray? SpeedCurves => (_level.root["sharpfai"] as JObject)?["speedCurves"] as JArray;

    private (JArray Before, JArray After)? RemapSpeedCurves(Func<int, int> map)
    {
        if (SpeedCurves is not { Count: > 0 } before) return null;
        var after = (JArray)before.DeepClone();
        foreach (var curve in after.OfType<JObject>().ToArray())
        {
            if (curve["first"]?.Type != JTokenType.Integer || curve["last"]?.Type != JTokenType.Integer) continue;
            int first = map(curve.Value<int>("first")), last = map(curve.Value<int>("last"));
            if (first >= last) curve.Remove();
            else
            {
                curve["first"] = first;
                curve["last"] = last;
            }
        }
        return (before, after);
    }

    private void RestoreSpeedCurves(JArray? curves)
    {
        if (curves is not null) _level.root["sharpfai"]!["speedCurves"] = curves;
    }

    internal SpeedCurve? FindSpeedCurve(int first, int last)
    {
        var item = SpeedCurves?.OfType<JObject>().FirstOrDefault(c =>
            JToken.DeepEquals(c["first"], new JValue(first)) && JToken.DeepEquals(c["last"], new JValue(last)));
        if (item?["points"] is not JArray points) return null;
        static double Number(JToken? value) => value?.Type is JTokenType.Float or JTokenType.Integer
            ? value.Value<double>() : double.NaN;
        var curve = new SpeedCurve(first, last, points.OfType<JObject>().Select(p =>
            new SpeedPoint(Number(p["time"]), Number(p["bpm"]), p["bend"] is null ? 0 : Number(p["bend"]))).ToList())
        {
            Mode = Enum.TryParse<SpeedCurveMode>(item.Value<string>("mode"), out var mode) ? mode : SpeedCurveMode.Milliseconds,
            BeatStep = item["beatStep"] is null ? 1 : Number(item["beatStep"]),
            Ease = Math.Max(0, Array.IndexOf(FreqTrackLogic.EaseNames, item.Value<string>("ease"))),
            Id = item.Value<string>("id") ?? ""
        };
        return curve.Valid ? curve : null;
    }

    private bool InSpeedRange(JObject action, int first, int last) =>
        Type(action) == "SetSpeed" && Floor(action) >= first && Floor(action) <= last;

    internal int SpeedEventCount(int first, int last) =>
        _actions.OfType<JObject>().Count(a => InSpeedRange(a, first, last));

    internal bool HasSpeedCurveConflict(int first, int last)
    {
        string? id = FindSpeedCurve(first, last)?.Id;
        return _actions.OfType<JObject>().Any(a => InSpeedRange(a, first, last) &&
            (string.IsNullOrEmpty(id) || a.Value<string>("sharpfaiCurveId") != id));
    }

    internal int ApplySpeedCurve(SpeedCurve curve)
    {
        var (first, last, points) = curve;
        if (!curve.Valid || first < (IsBranchDocument ? 0 : 1) || last > LastFloor || first >= last)
            throw new ArgumentException("Invalid speed envelope.");
        if (HasSpeedCurveConflict(first, last))
            throw new InvalidOperationException("The selection contains existing speed events.");
        curve = curve with { Id = FindSpeedCurve(first, last)?.Id is { Length: > 0 } savedId ? savedId : Guid.NewGuid().ToString("N") };
        if (_level.root["sharpfai"] is { } section && (section is not JObject ||
            section["speedCurves"] is not (null or JArray)))
            throw new InvalidDataException("Invalid sharpfai.speedCurves data.");

        // Ask the playback calculator for both the physical duration and the
        // SetSpeed angle span. Holds, pauses and multi-planet tiles can differ.
        var probe = SnapshotForPlayback();
        probe.root["settings"]!["countdownTicks"] = 1;
        var actions = new JArray(probe.root["actions"]!.Where(t =>
            t is not JObject a || !InSpeedRange(a, first, last)));
        for (int i = first; i < last; i++) actions.Add(SetSpeedEvent(i, 60));
        probe.root["actions"] = actions;
        Dictionary<int, FloorTimingCalculator.SpeedContext> contexts = [];
        var floors = FloorTimingCalculator.Calculate(ToLevel(probe.root), null, contexts);
        double duration = (floors[last].EntryTime - floors[first].EntryTime) * 60000 / curve.AverageBpm;
        if (!double.IsFinite(duration) || duration <= 0)
            throw new InvalidOperationException("The selected interval has no playable duration.");

        List<JObject> generated = [];
        double elapsed = 0;
        double nextBeat = 0;
        double totalBeats = floors[last].EntryTime - floors[first].EntryTime;
        for (int i = first; i < last; i++)
        {
            double beats = floors[i + 1].EntryTime - floors[i].EntryTime;
            if (beats <= 0) continue;
            double angle = contexts[i].AngleDegrees;
            double floorBeat = floors[i].EntryTime - floors[first].EntryTime;
            if (curve.Mode == SpeedCurveMode.Tiles)
            {
                generated.Add(SetSpeedEvent(i, curve.Evaluate((double)(i - first) / (last - first))));
                continue;
            }
            if (curve.Mode == SpeedCurveMode.Beats)
            {
                while (nextBeat < floorBeat + beats - 1e-9)
                {
                    var speed = SetSpeedEvent(i, curve.Evaluate(nextBeat / totalBeats));
                    speed["angleOffset"] = angle * Math.Max(0, (nextBeat - floorBeat) / beats);
                    generated.Add(speed);
                    nextBeat += curve.BeatStep;
                }
                continue;
            }
            double position = 0;
            while (position < beats)
            {
                double time = Math.Min(1, elapsed / duration);
                double bpm = curve.Evaluate(time);
                var speed = SetSpeedEvent(i, bpm);
                speed["angleOffset"] = angle * (position / beats);
                generated.Add(speed);
                double step = Math.Min(1, (beats - position) * 60000 / bpm);
                elapsed += step;
                if (step < 1) break;
                position += bpm / 60000;
            }
        }
        generated.Add(SetSpeedEvent(last, points[^1].Bpm));
        foreach (var action in generated) action["sharpfaiCurveId"] = curve.Id;

        var before = SpeedCurves;
        var after = new JArray(before?.Where(token => token is not JObject c ||
            c.Value<int>("last") <= first || c.Value<int>("first") >= last) ?? []);
        after.Add(curve.Json());
        var removed = _actions.Select((item, index) => (item, index))
            .Where(pair => pair.item is JObject a && InSpeedRange(a, first, last)).ToArray();
        bool created = _level.root["sharpfai"] is null;
        Apply(new(
            () =>
            {
                foreach (var (item, index) in removed.Reverse()) _actions.RemoveAt(index);
                foreach (var action in generated) _actions.Add(action);
                _level.root["sharpfai"] ??= new JObject();
                _level.root["sharpfai"]!["speedCurves"] = after;
            },
            () =>
            {
                for (int i = 0; i < generated.Count; i++) _actions.RemoveAt(_actions.Count - 1);
                foreach (var (item, index) in removed) _actions.Insert(index, item);
                if (created) _level.root.Remove("sharpfai");
                else if (before is null) ((JObject)_level.root["sharpfai"]!).Remove("speedCurves");
                else _level.root["sharpfai"]!["speedCurves"] = before;
            }, true));
        return generated.Count;

    }
}
