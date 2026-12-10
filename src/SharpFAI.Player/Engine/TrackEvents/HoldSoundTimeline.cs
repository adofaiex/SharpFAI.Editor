using SharpFAI.Framework;
using SharpFAI.Player.Engine.Events;

namespace SharpFAI.Player.Engine;

// Shared by the inspector and the hold sound scheduler.
internal sealed class HoldSoundTimeline
{
    internal sealed record State(string Start = "Fuse", string Loop = "Fuse", string End = "Fuse",
        string Mid = "Fuse", string MidType = "Once", double MidDelayBeats = .5, string MidTiming = "End", float Volume = 1);
    internal static readonly State Default = new(Mid: "None");
    private readonly EventStateHistory<HoldSoundEvent, State> _history;
    internal TriggeredEventSchedule<HoldSoundEvent> Triggers { get; }
    internal HoldSoundTimeline(IReadOnlyList<PlaybackEvent> events, IReadOnlyList<Floor> floors, double[] times, double[]? bpms)
    {
        Triggers = new(events.Any(e => e is HoldSoundEvent) ? TimedEventSchedule.Build<HoldSoundEvent>(events, floors, times, bpms) : []);
        _history = new(Triggers, Default, (state, entry) => Apply(state, entry.Event));
    }

    internal State At(double time) => _history.At(time);

    private static State Apply(State value, HoldSoundEvent e)
    {
        return new(
            Sound(e.Enabled("holdStartSound", e.Start), value.Start),
            Sound(e.Enabled("holdLoopSound", e.Loop), value.Loop),
            Sound(e.Enabled("holdEndSound", e.End), value.End),
            Sound(e.Enabled("holdMidSound", e.Mid), value.Mid, mid: true),
            e.Enabled("holdMidSoundType", e.MidType) switch { "0" or "Once" => "Once", "1" or "Repeat" => "Repeat", _ => value.MidType },
            e.Enabled("holdMidSoundDelay", e.MidDelay) is float delay && float.IsFinite(delay) ? Math.Max(0, delay) : value.MidDelayBeats,
            e.Enabled("holdMidSoundTimingRelativeTo", e.MidTiming) switch { "0" or "Start" => "Start", "1" or "End" => "End", _ => value.MidTiming },
            e.Enabled("holdSoundVolume", e.Volume) is float volume && float.IsFinite(volume) ? Math.Clamp(volume / 100, 0, 1) : value.Volume);
    }

    private static string Sound(string? text, string fallback, bool mid = false) => text switch
    {
        "0" or "Fuse" => "Fuse",
        "1" when mid => "SingSing",
        "SingSing" when mid => "SingSing",
        "None" or "1" => "None",
        "2" when mid => "None",
        _ => fallback,
    };
}
