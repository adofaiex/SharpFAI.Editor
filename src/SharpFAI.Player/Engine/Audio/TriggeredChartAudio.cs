using SharpFAI.Framework;
using SharpFAI.Player.Engine.Events;
using Thrust.Audio;

namespace SharpFAI.Player.Engine.Audio;

/// <summary>Shares the transport's trigger rules. Only triggered charts need a mutable schedule.</summary>
internal sealed class TriggeredChartAudio(ScheduledEvent<PlaySoundEvent>[] plays, HoldSoundTimeline holds,
    List<int> holdFloors, EventSoundBank bank, LevelRenderer.PlaybackTimeline timing)
{
    internal TriggeredEventSchedule<PlaySoundEvent> Play { get; } = new(plays);
    internal HoldSoundTimeline Holds => holds;
    internal DecodedAudio? AutomaticExport { get; private set; }

    internal bool HasCollisions { get; private set; }
    private bool _canPredict;
    private volatile bool _predict;
    private EventSoundMix.Index _fixed = new([]), _automatic = new([]), _active = new([]);
    private EventSoundMix.Index Current => _predict ? _automatic : Volatile.Read(ref _active);
    internal DecodedAudio? Freeze() => EventSoundMix.Create(new(_fixed.Voices.Concat(Voices())));
    private int _playRevision, _holdRevision;
    private readonly Dictionary<PlaySoundEvent, Sound?> _samples = [];
    private sealed record Sound(DecodedAudio Clip, double Offset, double Pitch, double Duration, float Gain);

    private Sound? Resolve(PlaySoundEvent e)
    {
        if (_samples.TryGetValue(e, out var cached)) return cached;
        string name = EventSoundBank.Name(e.Enabled("hitsound", e.Sound) ?? "Kick");
        double pitch = (e.Enabled("pitch", e.Pitch) ?? 100) / 100;
        double offset = (e.Enabled("offset", e.OffsetMs) ?? 0) / 1000;
        double duration = (e.Enabled("playDuration", e.DurationMs) ?? 0) / (1000 * timing.Pitch);
        double lead = EventSoundBank.Lead(name);
        float gain = ChartEventAudio.Gain(e.Enabled("hitsoundVolume", e.Volume) ?? 100);
        if (e.EventTag == "sharpfai_branch_hitsound") gain *= .85f;
        return _samples[e] = gain > 0 && pitch > 0 && double.IsFinite(pitch) &&
            bank.Resolve(name, external: true) is { } clip
            ? new(clip, offset + lead, pitch, duration > 0 ? duration + lead : 0, gain) : null;
    }

    internal IEnumerable<EventSoundMix.Voice> Voices()
    {
        foreach (var item in Play.Active)
            if (Resolve(item.Event) is { } sound && EventSoundMix.Voice.At(sound.Clip,
                item.Timing.Start / timing.Pitch - sound.Offset, sound.Gain, sound.Pitch, sound.Duration,
                protectAttack: item.Event.EventTag == "sharpfai_branch_hitsound") is { } voice)
                yield return voice;

        foreach (int i in holdFloors)
        {
            double entry = timing.EntryTimes[i], start = entry / timing.Pitch, end = timing.EntryTimes[i + 1] / timing.Pitch;
            if (!(end > start)) continue;
            var state = holds.At(entry);
            if (state.Volume <= 0) continue;
            if (Hold("Start", state.Start, start) is { } attack) yield return attack;
            if (Hold("Loop", state.Loop, start, end - start) is { } loop) yield return loop;
            if (Hold("End", state.End, end) is { } release) yield return release;
            double beat = 60 / timing.FloorBpms[i] / timing.Pitch;
            double delay = state.MidDelayBeats * beat;
            if (state.Mid == "None" || !(delay > 0) || !double.IsFinite(delay)) continue;
            // Do not schedule a mid cue at either boundary, even for an exact multiple.
            int limit = state.MidType == "Once" ? 1 : (int)Math.Min(40000, Math.Ceiling((end - start) / delay));
            for (int n = 1; n <= limit; n++)
            {
                double at = state.MidTiming == "Start" ? start + n * delay : end - n * delay;
                if (at <= start || at >= end) break;
                if (Hold("Mid", state.Mid, at) is { } mid) yield return mid;
            }

            EventSoundMix.Voice? Hold(string phase, string preset, double time, double length = 0)
            {
                if (preset == "None") return null;
                string name = "Heldbeat" + phase + preset;
                return EventSoundMix.Voice.At(bank.Resolve(name), time - EventSoundBank.Lead(name), state.Volume,
                    duration: length, loop: length > 0);
            }
        }
    }

    internal bool TryBind(IReadOnlyList<PlaybackEvent> events, List<Floor> floors, LevelRenderer.PlaybackTimeline timeline,
        List<EventSoundMix.Voice> fixedSounds, Action<TriggeredChartAudio>? bind, out DecodedAudio? track)
    {
        track = null;
        if (!Play.Authored.Any(e => !string.IsNullOrEmpty(e.Event.EventTag)) &&
            !holds.Triggers.Authored.Any(e => !string.IsNullOrEmpty(e.Event.EventTag))) return false;
        if (!events.Any(e => e.IsActive && e is (InputEvent or ConditionalDecorationEvent or
            AddImageDecoration { Hitbox: "Event" or "2" }))) return false;
        var router = ImageDecorationTimeline.SoundRouter(events, floors, timeline);
        router.BindTimedEffects(floors, timeline.FloorBpms, null, null, audio: this);
        if (!Play.HasBindings && !holds.Triggers.HasBindings) return false;

        // Export runs before video frames are rendered. Evaluate automatic judgments once on an
        // isolated router, without fabricating physical input or changing the live judge's history.
        router.TriggerAutomaticConditions(0, timeline.EntryTimes.Length - 1, timeline.EntryTimes);
        _fixed = new(fixedSounds);
        _automatic = new(Voices());
        AutomaticExport = EventSoundMix.Create(_fixed, () => _automatic, _automatic.End);
        HasCollisions = router.HasCollisionBindings;
        _canPredict = !router.HasPhysicalBindings;
        _predict = _canPredict;
        router.ResetTriggers();
        if (bind is null) { track = AutomaticExport; return true; }

        double tail = 0;
        var unconditional = Play.Active.Select(e => e.Event).ToHashSet();
        foreach (var item in Play.Authored)
            if (!unconditional.Contains(item.Event) && Resolve(item.Event) is { } sound)
            {
                double duration = sound.Clip.Duration / sound.Pitch;
                if (sound.Duration > 0) duration = Math.Min(duration, sound.Duration);
                tail = Math.Max(tail, duration - sound.Offset + Math.Max(0, item.Timing.Start - timing.EntryTimes[item.Anchor]) / timing.Pitch);
            }
        Refresh(force: true);
        long frames = (long)Math.Ceiling((Math.Max(0, timeline.LevelDuration) / timing.Pitch + tail) * EventSoundMix.Rate);
        track = EventSoundMix.Create(_fixed, () => Current,
            Math.Max(frames, Math.Max(_active.End, AutomaticExport?.FrameCount ?? 0)));
        bind(this);
        return true;
    }

    internal bool RefreshPlayback(bool manual)
    {
        bool predict = !manual && _canPredict;
        bool switched = predict != _predict;
        _predict = predict;
        // Automatic judgments are already known. Do not restart the music or rebuild a growing
        // schedule at every automatic hit on a chart that binds sounds to Perfect.
        return predict ? switched : Refresh(switched);
    }

    internal bool Refresh(bool force = false)
    {
        if (!force && _playRevision == Play.Revision && _holdRevision == holds.Triggers.Revision) return false;
        Volatile.Write(ref _active, new(Voices()));
        (_playRevision, _holdRevision) = (Play.Revision, holds.Triggers.Revision);
        return true;
    }
}
