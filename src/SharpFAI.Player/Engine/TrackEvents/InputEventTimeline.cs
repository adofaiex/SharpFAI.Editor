using SharpFAI.Framework;
using SharpFAI.Player.Engine.Events;

namespace SharpFAI.Player.Engine;

internal sealed class InputEventTimeline
{
    private readonly ScheduledEvent<InputEvent>[][] _rules = new ScheduledEvent<InputEvent>[16][];
    internal readonly HashSet<(int Floor, string Tag)> BoundTags = [];

    internal InputEventTimeline(IReadOnlyList<PlaybackEvent> events, IReadOnlyList<Floor> floors,
        double[] times, double[]? bpms)
    {
        var schedule = TimedEventSchedule.Build<InputEvent>(events, floors, times, bpms);
        for (int state = 0; state < 2; state++)
            for (int target = 0; target < 8; target++)
                _rules[state * 8 + target] = schedule.Where(entry =>
                    State(entry.Event) == state && Target(entry.Event) == target).ToArray();
        foreach (var entry in schedule)
            if (Target(entry.Event) >= 0 && State(entry.Event) >= 0 && Tag(entry.Event) is { } tag)
                BoundTags.Add((entry.Event.Floor, tag));
    }

    internal InputEvent? At(int target, bool pressed, double time)
    {
        var rules = _rules[(pressed ? 0 : 8) + target];
        int low = 0, high = rules.Length;
        while (low < high)
        {
            int middle = (low + high) >> 1;
            if (rules[middle].Timing.Start <= time) low = middle + 1;
            else high = middle;
        }
        return low > 0 ? rules[low - 1].Event : null;
    }

    internal static string? Tag(InputEvent item) => item.Enabled("targetEventTag", item.TargetEventTag) is { Length: > 0 } tag &&
        tag is not ("NONE" or "无" or "無" or "AUCUN" or "ŽÁDNÝ" or "NICHTS") ? tag : null;

    private static int State(InputEvent item) => item.Enabled("state", item.State) switch
    {
        null or "Down" or "0" => 0,
        "Up" or "1" => 1,
        _ => -1,
    };

    private static int Target(InputEvent item) => item.Enabled("target", item.Target) switch
    {
        null or "Any" or "0" => 0,
        "Action1" or "1" => 1,
        "Action2" or "2" => 2,
        "Confirm" or "3" => 3,
        "Up" or "4" => 4,
        "Down" or "5" => 5,
        "Left" or "6" => 6,
        "Right" or "7" => 7,
        _ => -1,
    };
}
