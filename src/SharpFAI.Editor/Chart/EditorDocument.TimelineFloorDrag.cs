using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Timing;
using SharpFAI.Events;
using SharpFAI.Player.Engine;
using SharpFAI.Serialization;

namespace SharpFAI.Editor.Chart;

internal sealed partial class EditorDocument
{
    internal TimelineFloorRetime? PrepareTimelineFloorRetime(int floor, LevelRenderer.PlaybackTimeline timing, double duration)
    {
        // Floor 1 anchors the beat grid and the opening interval includes a fixed countdown.
        if (floor < 2 || floor > LastFloor || timing.EntryTimes.Length != LastFloor + 1 ||
            timing.FloorBpms.Length != timing.EntryTimes.Length || IsMidspinAt(floor - 1) || IsMidspinAt(floor) ||
            !EditorTimeSignatures.IsValidBpm(timing.SnapBpm))
            return null;

        double previous = timing.EntryTimes[floor - 1], current = timing.EntryTimes[floor];
        double? next = floor < LastFloor ? timing.EntryTimes[floor + 1] : null;
        double previousBpm = timing.FloorBpms[floor - 1], restoreBpm = timing.FloorBpms[floor];
        if (!double.IsFinite(previous) || !double.IsFinite(current) || !double.IsFinite(duration) ||
            current < 0 || current > duration || current - previous <= TimelineFloorRetime.TimeTolerance ||
            (next is double end && (!double.IsFinite(end) || end - current <= TimelineFloorRetime.TimeTolerance)) ||
            !EditorTimeSignatures.IsValidBpm(previousBpm) || !EditorTimeSignatures.IsValidBpm(restoreBpm) ||
            !TryFindBoundarySpeed(floor - 1, out _) || !TryFindBoundarySpeed(floor, out _))
            return null;

        return new(this, ChangeVersion, floor, previous, current, next, duration, previousBpm, restoreBpm);
    }

    internal bool ApplyTimelineFloorRetime(TimelineFloorRetime retime, double target)
    {
        if (retime.Document != this || retime.Version != ChangeVersion || !retime.TryTempoAt(target, out double bpm) ||
            !TryFindBoundarySpeed(retime.Floor - 1, out JObject? previous) ||
            !TryFindBoundarySpeed(retime.Floor, out JObject? restore))
            return false;

        var beforeSpeed = ChangeSpeed(previous, retime.Floor - 1, bpm);
        var afterSpeed = ChangeSpeed(restore, retime.Floor, retime.RestoreBpm);
        Apply(new(() => { beforeSpeed.Redo(); afterSpeed.Redo(); },
            () => { afterSpeed.Undo(); beforeSpeed.Undo(); }, Events: true));
        return true;

        (Action Redo, Action Undo) ChangeSpeed(JObject? existing, int floor, double speed)
        {
            if (existing is null)
            {
                JObject added = new()
                {
                    ["floor"] = floor, ["eventType"] = "SetSpeed", ["speedType"] = "Bpm",
                    ["beatsPerMinute"] = speed, ["bpmMultiplier"] = 1d, ["angleOffset"] = 0d,
                };
                return (() => _actions.Add(added), added.Remove);
            }

            JToken? beforeType = existing["speedType"], beforeBpm = existing["beatsPerMinute"];
            return (() => { existing["speedType"] = "Bpm"; existing["beatsPerMinute"] = speed; }, () =>
            {
                Restore("speedType", beforeType);
                Restore("beatsPerMinute", beforeBpm);
            });

            void Restore(string key, JToken? value)
            {
                if (value is null) existing.Remove(key);
                else existing[key] = value;
            }
        }
    }

    private bool TryFindBoundarySpeed(int floor, out JObject? last)
    {
        last = null;
        IEnumerable<JToken> items = _eventsByFloor.GetValueOrDefault(floor) switch
        {
            List<JToken> group => group,
            JToken single => [single],
            _ => [],
        };
        JsonSerializer? serializer = null;
        foreach (var item in items)
        {
            if (item is not JObject action || Type(action) != "SetSpeed") continue;
            serializer ??= JsonSerializer.Create(EventJsonConverter.GetJsonSettings());
            try
            {
                // Offset events can mix inherited and local BPM inside a single tile.
                if (action.ToObject<SetSpeed>(serializer) is not { AngleOffset: 0 }) return false;
            }
            catch (JsonException) { return false; }
            last = IsActiveFloorEvent(action) ? action : null;
        }
        return true;
    }
}
