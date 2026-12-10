using Newtonsoft.Json.Linq;
using SharpFAI.Player.Engine;
using Mode = SharpFAI.Serialization.EventEnums.CamMovementType;

namespace SharpFAI.Editor.Widgets;

internal enum CameraCurveChannel { X, Y, Rotation, Zoom }

internal sealed class CameraCurves
{
    internal readonly record struct Section(double Start, CameraTimeline.CurveValue Value, JObject? Source, bool Break);
    internal readonly record struct Key(JObject Source, CameraCurveChannel Channel, TrackTiming Timing,
        float PlotValue, float AuthoredValue, double SecondsPerBeat, bool Truncated)
    {
        public double End => Timing.Start + Timing.Duration;
    }

    internal sealed record Track(CameraCurveChannel Channel, string Label, Section[] Sections, Key[] Keys)
    {
        internal int SectionAt(double time)
        {
            int first = 0, last = Sections.Length;
            while (first < last)
            {
                int middle = first + (last - first) / 2;
                if (Sections[middle].Start <= time) first = middle + 1;
                else last = middle;
            }
            return first - 1;
        }

        internal float At(double time) => Sections[SectionAt(time)].Value.At(time);
    }

    internal readonly record struct ModeSpan(double Start, Mode Mode);

    public Track[] Tracks { get; }
    public ModeSpan[] Modes { get; }
    public bool HasRepeats { get; }

    internal int ModeAt(double time)
    {
        int first = 0, last = Modes.Length;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (Modes[middle].Start <= time) first = middle + 1;
            else last = middle;
        }
        return first - 1;
    }

    public CameraCurves(CameraTimeline.CurveSnapshot snapshot, IEnumerable<JToken> actions, double[] bpms)
    {
        var sources = actions.ToArray();
        List<ModeSpan> modes = [new(double.NegativeInfinity, snapshot.Initial.Mode)];
        foreach (var frame in snapshot.Frames)
            if (frame.Pose.Mode != modes[^1].Mode)
                modes.Add(new(frame.Schedule.Timing.Start, frame.Pose.Mode));
        Modes = modes.ToArray();
        Tracks =
        [
            Build(CameraCurveChannel.X, "CameraCurveX"),
            Build(CameraCurveChannel.Y, "CameraCurveY"),
            Build(CameraCurveChannel.Rotation, "CameraCurveRotation"),
            Build(CameraCurveChannel.Zoom, "CameraCurveZoom"),
        ];
        HasRepeats = snapshot.HasRepeats;

        Track Build(CameraCurveChannel channel, string label)
        {
            var current = Value(snapshot.Initial, channel);
            List<Section> sections = [new(double.NegativeInfinity, current, null, false)];
            List<(int Section, Key Key)> keys = [];
            Mode mode = snapshot.Initial.Mode;
            foreach (var frame in snapshot.Frames)
            {
                var (item, anchor, timing, _, _) = frame.Schedule;
                var value = Value(frame.Pose, channel);
                bool breaks = (channel is CameraCurveChannel.X or CameraCurveChannel.Y) && frame.Pose.Mode != mode;
                mode = frame.Pose.Mode;
                var position = item.Enabled("position", item.Position);
                float? authored = channel switch
                {
                    CameraCurveChannel.X => position?.X,
                    CameraCurveChannel.Y => position?.Y,
                    CameraCurveChannel.Rotation => item.Enabled("rotation", item.Rotation),
                    _ => item.Enabled("zoom", item.Zoom),
                };
                var source = (uint)item.SourceIndex < (uint)sources.Length ? sources[item.SourceIndex] as JObject : null;
                bool editable = source is not null && authored is float number && float.IsFinite(number) &&
                    (channel != CameraCurveChannel.Zoom || number >= 0);
                if (!breaks && current == value && !editable) continue;

                current = value;
                int section = sections.Count;
                sections.Add(new(timing.Start, value, source, breaks));
                if (editable)
                {
                    double bpm = (uint)anchor < (uint)bpms.Length ? bpms[anchor] : 0;
                    keys.Add((section, new(source!, channel, timing, value.To, authored!.Value,
                        bpm > 1e-6 ? 60 / bpm : .5, false)));
                }
            }
            return new(channel, label, sections.ToArray(), keys.Select(entry => entry.Key with
            {
                Truncated = entry.Section + 1 < sections.Count && sections[entry.Section + 1].Start < entry.Key.End,
            }).OrderBy(key => key.End).ToArray());
        }
    }

    private static CameraTimeline.CurveValue Value(CameraTimeline.CurvePose pose, CameraCurveChannel channel) => channel switch
    {
        CameraCurveChannel.X => pose.X,
        CameraCurveChannel.Y => pose.Y,
        CameraCurveChannel.Rotation => pose.Rotation,
        _ => pose.Zoom,
    };
}
