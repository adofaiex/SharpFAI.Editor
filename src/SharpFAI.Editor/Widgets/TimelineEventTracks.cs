using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Player.Engine;
using SharpFAI.Serialization;
using SharpFAI.Util;
using System.Globalization;

namespace SharpFAI.Editor.Widgets;

internal readonly record struct TimelineEventMarker(double Time, int Floor, string Type, JToken Source, bool Enabled,
    double Duration = 0)
{
    public double End => Time + (double.IsFinite(Duration) && Duration > 0 ? Duration : 0);
    public bool HasSpan => End > Time + 1e-9;
}
internal sealed record TimelineEventTrack(string Label, uint Color, TimelineEventMarker[] Events);
internal readonly record struct TimelineEventGroup(TimelineEventTrack Track, int First, int End, int[]? Indices = null)
{
    public int Count => Indices?.Length ?? (End - First);
    public int At(int offset) => Indices is null ? First + offset : Indices[offset];
}

internal static class TimelineEventTracks
{
    private enum Lane { Timing, Camera, Decoration, Effects }

    public static int Count(bool timing, bool effects) => (timing ? 1 : 0) + (effects ? 3 : 0);

    public static TimelineEventTrack[] Build(EditorDocument chart, LevelRenderer.PlaybackTimeline timing,
        bool showTiming, bool showEffects, double duration)
    {
        if (!showTiming && !showEffects) return [];
        List<TimelineEventMarker> times = [], cameras = [], decorations = [], effects = [];
        foreach (var token in chart.ActionTokens)
            Add(token, decoration: false);
        if (showEffects)
            foreach (var token in chart.Decorations)
                Add(token, decoration: true);

        var rows = new List<TimelineEventTrack>(4);
        if (showTiming)
            rows.Add(Make("TimelineTimingEvents", WidgetDraw.U32(241, 186, 98), times));
        if (showEffects)
        {
            rows.Add(Make("TimelineCameraEvents", WidgetDraw.U32(112, 177, 240), cameras));
            rows.Add(Make("Decorations", WidgetDraw.U32(107, 206, 161), decorations));
            rows.Add(Make("TimelineEffectEvents", WidgetDraw.U32(190, 154, 228), effects));
        }
        return rows.ToArray();

        void Add(JToken token, bool decoration)
        {
            JObject? action = token as JObject;
            int floor;
            string type;
            if (action is not null)
            {
                floor = EditorDocument.Floor(action);
                type = EditorDocument.Type(action);
            }
            else if (TwirlEventToken.TryGetFloor(token, out floor)) type = "Twirl";
            else return;

            if (type.Length == 0 || (uint)floor >= (uint)timing.EntryTimes.Length) return;
            Lane lane = decoration ? Lane.Decoration : Classify(type);
            if (lane == Lane.Timing ? !showTiming : !showEffects) return;
            double bpm = timing.FloorBpms[floor];
            double time = timing.EntryTimes[floor];
            if (lane != Lane.Timing && action?["angleOffset"] is JValue angle &&
                (action["disabled"] as JObject)?["angleOffset"] is not JValue { Value: true })
            {
                double offset = angle.Type is JTokenType.Float or JTokenType.Integer ? angle.Value<double>()
                    : double.TryParse(angle.Value as string, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
                time += offset / 180 * (bpm > 1e-6 ? 60 / bpm : .5);
            }
            if (!double.IsFinite(time)) return;
            bool enabled = action?["active"] is not JValue { Value: false };
            double eventDuration = EventDuration(action, type, floor, bpm, timing.EntryTimes, enabled);
            var items = lane switch { Lane.Timing => times, Lane.Camera => cameras, Lane.Decoration => decorations, _ => effects };
            double start = Math.Clamp(time, 0, duration);
            double end = Math.Clamp(start + eventDuration, start, duration);
            items.Add(new(start, floor, type, token, enabled, end - start));
        }

        static double EventDuration(JObject? action, string type, int floor, double bpm,
            IReadOnlyList<double> entries, bool enabled)
        {
            if (!enabled || !(bpm > 1e-6)) return 0;
            // These events occupy the complete floor window in the runtime, including
            // the extra beats introduced by Pause/Hold/FreeRoam timing.
            if (type is "Pause" or "Hold" or "FreeRoam" && floor + 1 < entries.Count)
            {
                double natural = entries[floor + 1] - entries[floor];
                if (double.IsFinite(natural) && natural > 0) return natural;
            }
            if (action is null) return 0;
            double seconds = 0;
            if (type is "AddParticle" or "PlaySound" && Number(action["playDuration"], action, "playDuration") is double play)
                seconds = Math.Max(seconds, type == "AddParticle" ? play : play / 1000.0);
            if (Number(action["duration"], action, "duration") is double beats)
                seconds = Math.Max(seconds, Math.Max(0, beats) * 60.0 / bpm);
            return double.IsFinite(seconds) && seconds > 0 ? seconds : 0;
        }

        static double? Number(JToken? token, JObject action, string property) =>
            IsDisabled(action, property) ? null : token is JValue { Type: JTokenType.Integer or JTokenType.Float } value &&
                value.Value<double>() is double number && double.IsFinite(number) ? number : null;

        static bool IsDisabled(JObject action, string property) =>
            action["disabled"] is JObject disabled && disabled[property] is JValue { Value: true };

        TimelineEventTrack Make(string label, uint color, List<TimelineEventMarker> markers) =>
            new(label, color, ExtendPersistentSpans(markers, duration));

        static TimelineEventMarker[] ExtendPersistentSpans(List<TimelineEventMarker> markers, double duration)
        {
            if (markers.Count == 0) return [];
            var ordered = markers.OrderBy(item => item.Time).ToArray();
            List<int> openPersistent = [];
            for (int i = 0; i < ordered.Length; i++)
            {
                var marker = ordered[i];
                if (!marker.Enabled) continue;
                if (IsPersistent(marker.Type))
                {
                    bool? enabled = ReadBool(marker.Source, "enabled");
                    if (enabled == false)
                    {
                        Close(openPersistent, marker.Time, PersistentKey(marker));
                    }
                    else
                    {
                        bool disableOthers = ReadBool(marker.Source, "disableOthers") == true;
                        // State-changing effects close the previous instance of the same
                        // effect. disableOthers additionally closes all active filters.
                        if (disableOthers)
                            Close(openPersistent, marker.Time, filtersOnly: true);
                        else
                            Close(openPersistent, marker.Time, PersistentKey(marker));
                        openPersistent.Add(i);
                    }
                }
            }
            Close(openPersistent, duration);
            return ordered;

            void Close(List<int> indexes, double end, string? key = null, bool filtersOnly = false)
            {
                for (int n = indexes.Count - 1; n >= 0; n--)
                {
                    int index = indexes[n];
                    var item = ordered[index];
                    if (filtersOnly && !IsFilter(item.Type) || key is not null && PersistentKey(item) != key) continue;
                    double target = Math.Max(item.End, Math.Clamp(end, item.Time, duration));
                    ordered[index] = item with { Duration = target - item.Time };
                    indexes.RemoveAt(n);
                }
            }

            static bool IsPersistent(string type) => type is
                "SetFilter" or "SetFilterAdvanced" or "HallOfMirrors" or
                "Bloom" or "SetFrameRate" or "ScreenScroll" or "ScreenTile" or
                "ScalePlanets" or "SetPlanetRotation" or "CustomBackground";

            static bool IsFilter(string type) => type is "SetFilter" or "SetFilterAdvanced";

            static string PersistentKey(TimelineEventMarker marker)
            {
                if (!IsFilter(marker.Type)) return marker.Type;
                if (marker.Source is not JObject obj) return marker.Type;
                string filter = (string?)obj["filter"] ?? "";
                string plane = (string?)obj["plane"] ?? "";
                return $"Filter:{filter}:{plane}";
            }

            static bool? ReadBool(JToken source, string property) =>
                source is JObject obj && !IsDisabled(obj, property) &&
                obj[property] is JValue { Type: JTokenType.Boolean } value ? value.Value<bool>() : null;

            static bool IsDisabled(JObject action, string property) =>
                action["disabled"] is JObject disabled && disabled[property] is JValue { Value: true };
        }
    }

    private static Lane Classify(string type) => type switch
    {
        _ when FloorTimingEvents.Contains(type) => Lane.Timing,
        "MoveCamera" or "ShakeScreen" => Lane.Camera,
        "MoveDecorations" or "SetText" or "SetObject" or "SetParticle" or "EmitParticle" => Lane.Decoration,
        _ => Lane.Effects,
    };

    public static int LowerBound(TimelineEventMarker[] events, double time, int first = 0)
    {
        int last = events.Length;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (events[middle].Time < time) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    public static TimelineEventMarker DisplayMarker(ReadOnlySpan<TimelineEventMarker> events)
    {
        var displayed = events[0];
        foreach (var marker in events[1..])
            if (marker.HasSpan && (!displayed.HasSpan || marker.End > displayed.End))
                displayed = marker;
        return displayed;
    }

    /// <summary>Finds markers that can still be visible at <paramref name="time"/>.
    /// A span may start before the viewport, so a start-time lower bound alone is insufficient.</summary>
    public static int FirstIntersecting(TimelineEventMarker[] events, double time)
    {
        int first = LowerBound(events, time);
        // End times are not monotonic: an earlier persistent effect can outlive
        // a later point event. Scan the prefix so that such a span remains visible
        // after horizontal scrolling. Event lanes are small compared with the
        // waveform, and this path runs once per lane per frame.
        for (int index = first - 1; index >= 0; index--)
            if (events[index].End > time + 1e-9)
                first = index;
        return first;
    }
}
