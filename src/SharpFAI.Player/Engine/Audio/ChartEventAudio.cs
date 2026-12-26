using Newtonsoft.Json.Linq;
using SharpFAI.Framework;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Serialization;
using Thrust.Audio;

namespace SharpFAI.Player.Engine.Audio;

internal static class ChartEventAudio
{
    internal static DecodedAudio? Build(Level level, string path, List<Floor> floors,
        LevelRenderer.PlaybackTimeline timeline, LevelPlaybackSettings settings, IReadOnlyList<PlaybackEvent> events,
        bool raw, bool firstHit, CancellationToken token, Action<string>? warn, Action<TriggeredChartAudio>? bind)
    {
        if (timeline.EntryTimes.Length == 0 || floors.Count == 0) return null;
        var bank = new EventSoundBank(path, token, warn);
        var delayed = (level.root[LevelRenderer.PreviewDelayedHitsoundsKey] as JArray)?.Values<int>().ToHashSet();
        var changes = events.OfType<SetHitsoundEvent>().Where(e => e.IsActive && (uint)e.Floor < floors.Count)
            .ToLookup(e => e.Floor);
        var play = events.Any(e => e is PlaySoundEvent) ? TimedEventSchedule.Build<PlaySoundEvent>(events, floors,
            timeline.EntryTimes, Bpms(), preserveChartOrder: true) : [];
        var holds = new HoldSoundTimeline(events, floors, timeline.EntryTimes, Bpms());
        string normal = EventSoundBank.Name(settings.Hitsound);
        if (normal != "None" && EventSoundBank.BuiltIn(normal) is null) normal = "Kick"; // Older prepared packs.
        string? midspin = null;
        float volume = settings.HitsoundVolume;
        double rate = timeline.Pitch;
        var voices = new List<EventSoundMix.Voice>();
        var holdFloors = new List<int>();
        var notes = new List<double>();
        string? runSound = null;
        float runGain = 0;
        bool ordinary = normal is "Kick" or "None" && changes.Count == 0 &&
            !timeline.PlanetTrack.Any(x => x.HasHold || x.Count > 2) && timeline.FreeRoamCues is null;
        DecodedAudio? regular = null;
        if (ordinary)
        {
            if (normal == "Kick" && volume > 0)
                regular = HitsoundSynth.SynthesizeTimeline(timeline.EntryTimes, rate, .85f * volume,
                    floors, raw, firstHit, delayed, floatStem: true);
        }
        else
        {
            var multi = events.OfType<MultitapEvent>().Where(e => e.IsActive && e.Enabled("taps", e.Taps) > 1)
                .Select(e => e.Floor).ToHashSet();
            for (int i = 0; i < timeline.EntryTimes.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                foreach (var e in changes[i])
                {
                    bool middle = e.Enabled("gameSound", e.Target) is "Midspin" or "1";
                    if (e.Enabled("hitsound", e.Sound ?? "Kick") is { } sound)
                    {
                        if (middle) midspin = EventSoundBank.Name(sound);
                        else normal = EventSoundBank.Name(sound);
                    }
                    if (e.Enabled<float?>("hitsoundVolume", e.Volume ?? 100f) is { } v) volume = Gain(v);
                }
                bool previousMid = i > 0 && floors[i - 1].isMidspin;
                bool hold = HasHold(i), holdBoundary = hold || HasHold(i - 1) || previousMid && HasHold(i - 2);
                if (hold && i > 0 && i + 1 < floors.Count && !floors[i].isMidspin) holdFloors.Add(i);
                if (holdBoundary || i == 0 && !firstHit) continue;
                double time = timeline.EntryTimes[i] / rate;
                if (!floors[i].isMidspin)
                {
                    string sound = (previousMid || multi.Contains(i)) && midspin is not null ? midspin : normal;
                    double start = time + (delayed?.Contains(i) == true ? .001 : 0) - EventSoundBank.Lead(sound);
                    if (sound != "None" && volume > 0)
                    {
                        if (sound != runSound || volume != runGain || notes.Count > 0 && start - notes[^1] > 2)
                            FlushNotes();
                        runSound = sound;
                        runGain = volume;
                        notes.Add(start);
                    }
                    if (timeline.FreeRoamCues?.TryGetValue(i, out var roam) == true && i + 1 < floors.Count)
                    {
                        double beat = 60 / timeline.FloorBpms[i] / rate, end = timeline.EntryTimes[i + 1] / rate;
                        double beats = Math.Min(10000, roam.ExtraBeats + 1 - roam.CountdownTicks);
                        for (int half = 0; half * .5 < beats - 1e-7; half++)
                        {
                            double t = time + half * .5 * beat;
                            if (t >= end) break;
                            bool on = (half & 1) == 0;
                            Cue((on ? roam.OnBeat : roam.OffBeat).ToString(), t, volume * (on ? .8f : .7f));
                        }
                    }
                }
                if (i > 0 && i < timeline.PlanetTrack.Length && timeline.PlanetTrack[i].Count != timeline.PlanetTrack[i - 1].Count)
                    Cue(timeline.PlanetTrack[i].Count > timeline.PlanetTrack[i - 1].Count ? "VehiclePositive" : "VehicleNegative",
                        time, .6f * volume);
            }
            FlushNotes();
        }

        // Pause and FreeRoam write the same per-floor countdown; the last active event wins.
        // The conductor plays these hats at the chart's initial gain, independently of SetHitsound.
        Dictionary<int, int>? ticks = null;
        foreach (var e in events)
        {
            if (!e.IsActive || e.Floor <= 0 || e.Floor >= floors.Count - 1) continue;
            int? count = e switch
            {
                PauseAngleEvent p when !floors[e.Floor].isMidspin => p.Enabled("countdownTicks", p.CountdownTicks) ?? 0,
                FreeRoamEvent r when r.EventType == EventType.FreeRoam && r.Duration >= 2 =>
                    r.Enabled<int?>("countdownTicks", r.CountdownTicks) ?? 0,
                _ => null,
            };
            if (count.HasValue) (ticks ??= [])[e.Floor] = Math.Clamp(count.Value, 0, 12);
        }
        if (ticks is not null)
            foreach (var (floor, count) in ticks)
            {
                double beat = 60 / timeline.FloorBpms[floor] / rate, end = timeline.EntryTimes[floor + 1] / rate;
                for (int n = count; n > 0; n--) Cue("Hat", end - n * beat, settings.HitsoundVolume);
            }
        if (play.Length == 0 && holdFloors.Count == 0 && voices.Count == 0) return regular;
        if (EventSoundMix.Voice.At(regular, 0, 1) is { } main) voices.Add(main);

        var timed = new TriggeredChartAudio(play, holds, holdFloors, bank, timeline);
        if (timed.TryBind(events, floors, timeline, voices, bind, out var track)) return track;
        voices.AddRange(timed.Voices());
        return EventSoundMix.Create(new(voices));

        double[]? Bpms() => timeline.FloorBpms.Length == floors.Count ? timeline.FloorBpms : null;
        bool HasHold(int i) => (uint)i < timeline.PlanetTrack.Length && timeline.PlanetTrack[i].HasHold;

        void Cue(string name, double time, float gain)
        {
            if (EventSoundMix.Voice.At(bank.Resolve(name), time - EventSoundBank.Lead(name), gain * .85f) is { } v)
                voices.Add(v);
        }

        void FlushNotes()
        {
            if (notes.Count == 0) return;
            if (bank.Resolve(runSound!) is { } sample)
            {
                float gain = .85f * runGain;
                // Keep the existing dense retrigger / FFT mixer. Render only this instrument's run,
                // never a full chart-sized track for every preset or volume change.
                bool dense = false;
                for (int i = 1; i < notes.Count && !dense; i++)
                    dense = notes[i] - notes[i - 1] < .048;
                if (dense && notes[0] >= 0)
                {
                    double origin = Math.Floor(notes[0] * EventSoundMix.Rate) / EventSoundMix.Rate;
                    double[] times = notes.Select(t => t - origin).ToArray();
                    var group = HitsoundSynth.SynthesizeTimeline(times, 1, gain, skipPostProcessing: raw,
                        includeFirstFloorHit: true, preset: runSound!, floatStem: true);
                    if (EventSoundMix.Voice.At(group, origin, 1) is { } v) voices.Add(v);
                }
                else foreach (double start in notes)
                    if (EventSoundMix.Voice.At(sample, start, gain) is { } v) voices.Add(v);
            }
            notes.Clear();
        }
    }

    internal static float Gain(float percent) => float.IsFinite(percent) ? Math.Clamp(percent / 100, 0, 1) : 0;
}
