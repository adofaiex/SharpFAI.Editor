using Newtonsoft.Json.Linq;
using SharpFAI.Framework;
using SharpFAI.Player.Capture;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Audio;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Serialization;
using SharpFAI.Util;
using Thrust.Audio;

namespace SharpFAI.Player.Tests;

public class TestEventAudio
{
    private DirectoryInfo _folder = null!;
    private string Chart => Path.Combine(_folder.FullName, "level.adofai");

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("sharpfai-event-audio-");
        string sample = Path.Combine(_folder.CreateSubdirectory("fx").FullName, "cue.wav");
        // Distinct left/right ramps make wrong pitch, downmixing and off-by-one seeks visible.
        const int frames = 4096, rate = 24000;
        using var wav = new BinaryWriter(File.Create(sample));
        wav.Write("RIFF"u8); wav.Write(36 + frames * 4); wav.Write("WAVEfmt "u8); wav.Write(16);
        wav.Write((short)1); wav.Write((short)2); wav.Write(rate); wav.Write(rate * 4);
        wav.Write((short)4); wav.Write((short)16); wav.Write("data"u8); wav.Write(frames * 4);
        for (int i = 0; i < frames; i++) { wav.Write((short)(1000 + i * 2)); wav.Write((short)(-2000 - i * 2)); }
    }

    [TearDown] public void CleanUp() => _folder.Delete(true);

    private (Level Level, List<Floor> Floors, LevelRenderer.PlaybackTimeline Times, PlaybackEvent[] Events) Make(
        string actions, string preset = "None", int volume = 0, int rate = 100, int[]? angles = null)
    {
        var level = new Level(new Dictionary<string, object>
        {
            ["angleData"] = new JArray(angles ?? [0, 0, 0, 0]),
            ["settings"] = new JObject { ["version"] = 19, ["bpm"] = 120, ["pitch"] = rate, ["hitsound"] = preset,
                ["hitsoundVolume"] = volume, ["songFilename"] = "fx/cue.wav", ["separateCountdownTime"] = false },
            ["actions"] = JArray.Parse(actions),
        }).CreateSnapshot(Chart);
        var floors = level.CreateFloors(default, usePositionTrack: false, calculateLegacyEntryTimes: false);
        var events = PlaybackEventBinder.BindForPlayback(level);
        return (level, floors, LevelRenderer.BuildTimeline(level, floors, events), events);
    }

    private static short[] Read(DecodedAudio? audio, double seconds, int frames)
    {
        var result = new short[frames * 2];
        if (audio is null) return result;
        using var reader = audio.OpenReader();
        reader.Seek((long)Math.Round(seconds * audio.SampleRate));
        reader.Read(result);
        return result;
    }

    [Test]
    public void CustomSoundUsesItsOwnGainPitchOffsetDurationAndBeatRepeatsInPlaybackAndExport()
    {
        var (level, floors, times, events) = Make("""
            [{"floor":1,"eventType":"PlaySound","hitsound":"fx/cue.wav","hitsoundVolume":50,
              "pitch":200,"offset":25,"playDuration":8,"angleOffset":90,"eventTag":"echo"},
             {"floor":1,"eventType":"RepeatEvents","tag":"echo","repetitions":1,"interval":1},
             {"floor":1,"eventType":"PlaySound","hitsound":"fx/cue.wav","active":false}]
            """, rate: 200);
        var (path, music, hits) = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events);
        Assert.That(music!.ReadPcm().AsSpan().SequenceEqual(File.ReadAllBytes(path!).AsSpan(44)), Is.True);
        Assert.That(hits, Is.Not.Null);
        double first = (times.EntryTimes[1] + .25) / 2 - .025;
        foreach (double t in new[] { first + .25, first }) // seek backward for the second read
        {
            Assert.That(Read(hits, t - 1d / 48000, 4), Is.EqualTo(new short[] { 0, 0, 500, -1000, 501, -1001, 502, -1002 }));
            Assert.That(Read(hits, t + .004 - 1d / 48000, 2), Is.EqualTo(new short[] { 691, -1191, 0, 0 }));
        }
        string output = Path.Combine(_folder.FullName, "mix.wav");
        VideoExporter.WriteMixedWav(null, hits, 0, 1, .01, output, playbackRate: 2, hitsoundRate: 1, hitsoundStart: first);
        var wav = File.ReadAllBytes(output);
        Assert.That(BitConverter.ToInt16(wav, 44), Is.EqualTo(500).Within(1));
        Assert.That(BitConverter.ToInt16(wav, 46), Is.EqualTo(-1000).Within(1));
        Assert.That(wav.AsSpan(44 + 192 * 4).ContainsAnyExcept((byte)0), Is.False);
    }

    [Test]
    public void SetHitsoundCanMuteRestoreAndOverrideTheChartGainOnTheMidspinLanding()
    {
        var (level, floors, times, events) = Make("""
            [{"floor":0,"eventType":"SetHitsound","gameSound":"Hitsound","hitsound":"Kick","hitsoundVolume":75},
             {"floor":2,"eventType":"SetHitsound","gameSound":"Midspin","hitsound":"None","hitsoundVolume":25},
             {"floor":4,"eventType":"SetHitsound","hitsound":"Kick","hitsoundVolume":25},
             {"floor":5,"eventType":"SetHitsound","hitsound":"None"}]
            """, angles: [0, 0, 999, 180, 0, 0, 0]);
        Assert.That(floors.FindIndex(f => f.isMidspin), Is.EqualTo(2));
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events).Hitsound;
        var kick = EventSoundBank.BuiltIn("Kick")!;
        EventSoundMix.Voice Voice(float gain) => EventSoundMix.Voice.At(kick, 0, gain)!.Value;
        short[] Reference(float gain) => Read(EventSoundMix.Create(new([Voice(.85f * gain)])), 0, 4800);
        Assert.That(Read(hits, times.EntryTimes[1], 4800).SequenceEqual(Reference(.75f)), Is.True);
        Assert.That(Read(hits, times.EntryTimes[2], 4800), Is.All.Zero);
        Assert.That(Read(hits, times.EntryTimes[4], 4800).SequenceEqual(Reference(.25f)), Is.True);
        Assert.That(Read(hits, times.EntryTimes[5], 4800), Is.All.Zero);
    }

    [Test]
    public void PauseCountdownUsesChartGainEvenWhenOrdinaryHitsAreMuted()
    {
        var hat = EventSoundBank.BuiltIn("Hat");
        if (hat is null) Assert.Ignore("Requires the prepared Hat sample.");
        var (level, floors, times, events) = Make("""
            [{"floor":1,"eventType":"Pause","duration":4,"countdownTicks":2},
             {"floor":1,"eventType":"SetHitsound","hitsound":"None","hitsoundVolume":0}]
            """, volume: 80);
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events).Hitsound;
        double end = times.EntryTimes[2];
        var reference = EventSoundMix.Create(new([EventSoundMix.Voice.At(hat, end - 1, .85f * .8f)!.Value,
            EventSoundMix.Voice.At(hat, end - .5, .85f * .8f)!.Value]));
        Assert.That(hits, Is.Not.Null);
        Assert.That(hits!.ReadPcm().AsSpan().SequenceEqual(reference!.ReadPcm()), Is.True);
    }

    [Test]
    public void LoopFillsExactlyTheHoldAndMutesTheTwoOrdinaryBoundaryHits()
    {
        var loop = EventSoundBank.BuiltIn("HeldbeatLoopFuse");
        if (loop is null) Assert.Ignore("Requires prepared game event sounds.");
        var (level, floors, times, events) = Make("""
            [{"floor":1,"eventType":"Hold","duration":8},
             {"floor":1,"eventType":"SetHoldSound","holdStartSound":"None","holdEndSound":"None",
              "holdMidSound":"None","holdLoopSound":"Fuse","holdSoundVolume":25}]
            """, "Kick", 100);
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events).Hitsound;
        double start = times.EntryTimes[1], end = times.EntryTimes[2];
        var expected = EventSoundMix.Create(new([EventSoundMix.Voice.At(loop!, start, .25f, duration: end - start, loop: true)!.Value]));
        Assert.That(Read(hits, start, 2048).SequenceEqual(Read(expected, start, 2048)), Is.True);
        Assert.That(Read(hits, end - .05, 4800).SequenceEqual(Read(expected, end - .05, 4800)), Is.True);
        Assert.That(Read(hits, end - .05, 2400), Has.Some.Not.Zero);
    }

    [Test]
    public void PreparedBankDecodesEverySelectableInstrumentAndAllAdditionalCues()
    {
        var resources = typeof(EventSoundBank).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Resources.Audio.snd", StringComparison.Ordinal)).ToArray();
        if (resources.Length == 0)
        {
            Assert.That(EventSoundBank.BuiltIn("Kick")!.FrameCount, Is.Positive);
            Assert.That(EventSoundBank.AdditionalChoices, Is.Empty);
            return;
        }
        Assert.That(resources, Has.Length.EqualTo(39));
        foreach (var name in Enum.GetNames<EventEnums.HitSound>().Where(n => n != "None"))
            Assert.That(EventSoundBank.BuiltIn(name)?.FrameCount, Is.Positive, name);
        Assert.That(EventSoundBank.AdditionalChoices, Has.Length.EqualTo(12));
        foreach (var name in EventSoundBank.AdditionalChoices)
            Assert.That(new EventSoundBank(Chart, default).Resolve(name, external: true)?.FrameCount, Is.Positive, name);
    }

    [TestCase("Start"), TestCase("End")]
    public void HoldMidRepeatsAtTheSpecifiedBeatDistanceFromTheChosenBoundary(string anchor)
    {
        var sample = EventSoundBank.BuiltIn("HeldbeatMidSingSing");
        if (sample is null) Assert.Ignore("Requires prepared hold samples.");
        var (level, floors, times, events) = Make($$"""
            [{"floor":1,"eventType":"Hold","duration":3},
             {"floor":1,"eventType":"SetHoldSound","holdStartSound":"None","holdLoopSound":"None","holdEndSound":"None",
              "holdMidSound":"SingSing","holdMidSoundType":"Repeat","holdMidSoundDelay":1.5,
              "holdMidSoundTimingRelativeTo":"{{anchor}}","holdSoundVolume":25}]
            """, rate: 125);
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events).Hitsound;
        double start = times.EntryTimes[1] / 1.25, end = times.EntryTimes[2] / 1.25, spacing = 1.5 * .5 / 1.25;
        var expected = new List<EventSoundMix.Voice>();
        for (int n = 1; n * spacing < end - start; n++)
        {
            double beat = anchor == "Start" ? start + n * spacing : end - n * spacing;
            expected.Add(EventSoundMix.Voice.At(sample, beat - .212, .25f)!.Value);
        }
        Assert.That(expected.Count, Is.GreaterThan(1));
        Assert.That(hits!.ReadPcm().AsSpan().SequenceEqual(EventSoundMix.Create(new(expected))!.ReadPcm()), Is.True);
    }

    [Test]
    public void AddingOrRemovingACollisionBindingInTheEditorRebuildsTheSoundSchedule()
    {
        var (level, _, _, _) = Make("""
            [{"floor":1,"eventType":"PlaySound","hitsound":"fx/cue.wav","eventTag":"bell"}]
            """);
        var box = JObject.Parse("""{"floor":0,"eventType":"AddDecoration","hitbox":"Event","hitboxEventTag":"bell"}""");
        var settings = (JObject)level.root["settings"]!;
        var after = level.CreateSnapshot(Chart);
        after.root["decorations"] = new JArray(box);
        var added = LevelRenderer.PlanEditorRevision(level, null, settings, [new(0, true, box)]);
        var removed = LevelRenderer.PlanEditorRevision(after, level, settings);
        Assert.That(added.Layers.HasFlag(LevelRenderer.EditorLayers.Audio), Is.True);
        Assert.That(removed.Layers.HasFlag(LevelRenderer.EditorLayers.Audio), Is.True);
        var recolored = after.CreateSnapshot(Chart);
        recolored.root["decorations"]![0]!["color"] = "ee0000";
        Assert.That(LevelRenderer.PlanEditorRevision(after, recolored, settings).Layers.HasFlag(LevelRenderer.EditorLayers.Audio), Is.False);
    }

    [Test]
    public void EncodedVideoIncludesTheSoundAtTheActualCollisionTime()
    {
        string? ffmpeg = VideoExporter.FindFfmpeg();
        if (ffmpeg is null) Assert.Ignore("Requires ffmpeg.");
        var (level, floors, times, events) = Make("""
            [{"floor":0,"eventType":"AddDecoration","hitbox":"Event","hitboxEventTag":"bell"},
             {"floor":0,"eventType":"PlaySound","hitsound":"fx/cue.wav","eventTag":"bell"}]
            """);
        TriggeredChartAudio? controller = null;
        LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level),
            events: events, bind: c => controller = c);
        Assert.That(controller?.HasCollisions, Is.True);
        var router = ImageDecorationTimeline.SoundRouter(events, floors, times);
        router.BindTimedEffects(floors, times.FloorBpms, null, null, audio: controller);
        router.TriggerCollision(["bell"], .25);
        string output = Path.Combine(_folder.FullName, "video.mp4"), wav = Path.Combine(_folder.FullName, "events.wav");
        VideoExporter.WriteMixedWav(null, controller!.Freeze(), 0, 1, .6, wav);
        var request = new VideoExporter.Request(Chart, output, 32, 32, 10, false, 0, 0, false, PreferHardware: false);
        using (var encoder = VideoExporter.StartEncoder(request, 32, 32, null, ffmpeg!, false, null))
        {
            byte[] pixels = new byte[32 * 32 * 4];
            for (int i = 0; i < 6; i++) encoder.WriteFrame(pixels);
            encoder.Finish(true, attachAudio: (video, token) => VideoExporter.AttachEventAudio(ffmpeg!, video, wav, token));
        }
        Assert.That(Mp4Container.ReadVideo(output)?.Duration, Is.EqualTo(.6).Within(.001));
        var audio = VideoExporter.DecodeExportAudio(ffmpeg!, output, .6);
        Assert.That(Read(audio, .1, 200).Max(v => Math.Abs((int)v)), Is.LessThan(10));
        Assert.That(Read(audio, .28, 200).Max(v => Math.Abs((int)v)), Is.GreaterThan(500));
    }

    [Test]
    public void MissingSampleDoesNotMuteOtherEventsOrGuessAnotherFile()
    {
        var (level, floors, times, events) = Make("""
            [{"floor":1,"eventType":"PlaySound","hitsound":"fx/missing.wav"},
             {"floor":2,"eventType":"PlaySound","hitsound":"fx/cue.wav"}]
            """);
        List<string> warnings = [];
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events, warn: warnings.Add).Hitsound;
        Assert.That(warnings, Has.Count.EqualTo(1));
        Assert.That(warnings[0], Does.Contain("fx/missing.wav"));
        Assert.That(Read(hits, times.EntryTimes[1], 100), Is.All.Zero);
        Assert.That(Read(hits, times.EntryTimes[2], 1), Is.EqualTo(new short[] { 1000, -2000 }));
    }

    [Test]
    public void RemovingAnExternalSampleAfterLoadingDoesNotInterruptOtherVoices()
    {
        string first = Path.Combine(_folder.FullName, "fx", "removed.wav");
        File.Copy(Path.Combine(_folder.FullName, "fx", "cue.wav"), first);
        var (level, floors, times, events) = Make("""
            [{"floor":1,"eventType":"PlaySound","hitsound":"fx/removed.wav"},
             {"floor":1,"eventType":"PlaySound","hitsound":"fx/cue.wav"}]
            """);
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events).Hitsound;
        File.Delete(first);
        Assert.That(Read(hits, times.EntryTimes[1], 1), Is.EqualTo(new short[] { 1000, -2000 }));
    }

    [Test]
    public void BoundSoundsWaitForActualInputAndResetOnRewind()
    {
        var (level, floors, times, events) = Make("""
            [{"floor":1,"eventType":"SetInputEvent","target":"Confirm","targetEventTag":"bell"},
             {"floor":1,"eventType":"PlaySound","hitsound":"fx/cue.wav","eventTag":"bell"}]
            """);
        TriggeredChartAudio? controller = null;
        var hits = LevelRenderer.BuildAudio(level, Chart, floors, times, LevelPlaybackSettings.Read(level), events: events,
            bind: c => controller = c).Hitsound;
        Assert.That(controller, Is.Not.Null);
        var router = ImageDecorationTimeline.SoundRouter(events, floors, times);
        router.BindTimedEffects(floors, times.FloorBpms, null, null, audio: controller);
        double time = times.EntryTimes[1] + .125;
        Assert.That(Read(hits, times.EntryTimes[1], 256), Is.All.Zero);
        router.TriggerInput(1 << 3, pressed: true, time);
        controller!.Refresh();
        Assert.That(Read(hits, time, 1), Is.EqualTo(new short[] { 1000, -2000 }));
        router.ResetTriggers();
        controller.Refresh();
        Assert.That(Read(hits, time, 256), Is.All.Zero);
    }
}
