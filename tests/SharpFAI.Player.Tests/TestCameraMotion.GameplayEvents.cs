using Newtonsoft.Json.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Audio;
using SharpFAI.Player.Engine.Play;
using SharpFAI.Util;

namespace SharpFAI.Player.Tests;

public partial class TestCameraMotion
{
    [Test]
    public void HoldSoundRestoresConfigurationAcrossSeeksAndTriggeredChanges()
    {
        using var renderer = CreatePlayback(
            """{"floor":1,"eventType":"SetHoldSound","holdStartSound":1,"holdLoopSound":"None","holdEndSound":"None","holdMidSound":1,"holdMidSoundType":1,"holdMidSoundDelay":1.25,"holdMidSoundTimingRelativeTo":0,"holdSoundVolume":25}""",
            """{"floor":2,"eventType":"SetInputEvent","target":"Confirm","targetEventTag":"change"}""",
            """{"floor":2,"eventType":"SetHoldSound","eventTag":"change","holdSoundVolume":75,"holdMidSound":2,"holdStartSound":"Fuse","disabled":{"holdMidSound":true}}""");
        var times = Get<double[]>(renderer, "_entryTimes");
        var states = Get<ImageDecorationTimeline>(renderer, "_imageDecorations").HoldSounds!;
        Assert.That(states.At(times[1] - .01), Is.EqualTo(HoldSoundTimeline.Default));
        renderer.Seek(times[2] + .1);
        renderer.Play();
        var expected = new HoldSoundTimeline.State("None", "None", "None", "SingSing", "Repeat", 1.25, "Start", .25f);
        Assert.That(renderer.CurrentHoldSound, Is.EqualTo(expected));
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(renderer.CurrentHoldSound, Is.EqualTo(expected with { Start = "Fuse", Volume = .75f }));
        renderer.Seek(times[2] + .05);
        Assert.That(renderer.CurrentHoldSound, Is.EqualTo(expected));
        renderer.Restart();
        Assert.That(states.At(times[1] - .01), Is.EqualTo(HoldSoundTimeline.Default));
    }

    [Test]
    public void DefaultTextKeepsIndependentTweensAndUpdatesAnInputBoundTitleAtTheSameTime()
    {
        using var renderer = CreatePlayback(
            """{"floor":1,"eventType":"SetDefaultText","duration":4,"defaultTextColor":"000000","levelTitleText":"Before","levelTitlePosition":[100,40]}""",
            """{"floor":1,"eventType":"SetDefaultText","angleOffset":180,"duration":2,"defaultTextShadowColor":"ffffffff","defaultTextColor":"ff0000","disabled":{"defaultTextColor":true}}""",
            """{"floor":1,"eventType":"SetInputEvent","target":"Confirm","targetEventTag":"label"}""",
            """{"floor":1,"eventType":"SetDefaultText","eventTag":"label","levelTitleText":"After","perfectText":"Clear"}""");
        double start = Get<double[]>(renderer, "_entryTimes")[1];
        renderer.Seek(start + 1);
        renderer.Play();
        var style = renderer.CurrentDefaultText!;
        Assert.That(style.Title, Is.EqualTo("Before"));
        Assert.That(style.Color, Is.EqualTo(new Vector4(.5f, .5f, .5f, 1)));
        Assert.That(style.Shadow.X, Is.EqualTo(.5f).Within(.00001));
        Assert.That(style.Position, Is.EqualTo(new Vector2(50, 20)));
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(renderer.CurrentDefaultText, Is.EqualTo(style with { Title = "After", Perfect = "Clear" }));
        renderer.Seek(start + .5);
        Assert.That(renderer.CurrentDefaultText!.Title, Is.EqualTo("Before"));
        Assert.That(renderer.CurrentDefaultText!.Position, Is.EqualTo(new Vector2(25, 10)));
    }

    [Test]
    public void FreeRoamUsesGridOffsetAndRadiusAndJudgesTheExitHitNormally()
    {
        using var r = CreatePlayback(
            """{"floor":0,"eventType":"ScaleRadius","scale":150}""",
            """{"floor":1,"eventType":"FreeRoam","duration":8,"size":[3,2],"positionOffset":[-1,0],"outTime":2}""",
            """{"floor":1,"eventType":"FreeRoamRemove","position":[0,0],"size":[1,2]}""",
            """{"floor":1,"eventType":"FreeRoamTwirl","position":[2,0]}""",
            """{"floor":1,"eventType":"FreeRoamWarning","position":[2,0]}""");
        var roam = Get<ImageDecorationTimeline>(r, "_imageDecorations").FreeRoam!;
        var region = roam.AtFloor(1)!;
        var track = Get<ManualTrack>(r, "_manualTrack");
        Assert.That(region.LocalPosition, Is.EqualTo(Vector2.Zero), "The entry tile is the initial pivot.");
        Assert.That(region.PositionOf(new(0, 1)), Is.EqualTo(new Vector2(-1.5f, 1.5f)));
        Assert.That(region.CellAt(0, 1), Is.EqualTo(FreeRoamTimeline.Cell.Removed));
        Assert.That(region.CellAt(2, 0), Is.EqualTo(FreeRoamTimeline.Cell.Twirl | FreeRoamTimeline.Cell.Warning));
        bool clockwise = region.Clockwise;
        var session = r.PlaySession;
        session.Start(track, 1, region.Start);
        void Press(double time) => session.Advance(time, region.Start, time, [new(time, true, (int)Keys.A)], 1, freeRoam: roam);
        Press(region.Start + region.Beat);
        Assert.That(region.Current, Is.EqualTo(new Vector2i(2, 0)));
        Assert.That(region.Clockwise, Is.Not.EqualTo(clockwise));
        Assert.That(roam.Roles(track.Planets(1)).Pivot, Is.EqualTo(track.Planets(1).Orbit));
        Assert.That(session.Stats.Total, Is.Zero);
        Assert.That(session.ErrorMeter.Count, Is.Zero);
        session.Advance(region.End - .01, region.Start, region.End - .01, [], 1, freeRoam: roam);
        Assert.That(session.CurrentFloor, Is.EqualTo(1));
        Press(region.End);
        Assert.That(session.LastHit!.Value.Margin, Is.EqualTo(HitMargin.Perfect));
        Assert.That(session.CurrentFloor, Is.EqualTo(2));
        r.Restart();
        Assert.That(region.Current, Is.Null);
        Assert.That(roam.Roles(track.Planets(1)), Is.EqualTo(track.Planets(1)));
        session.Start(track, 1, region.Start);
        Press(region.Start + region.Beat * 2);
        Assert.That(region.Current, Is.Null, "A removed cell cannot be landed on.");
        Assert.That(session.Failed, Is.False);
        Assert.That(session.Stats.Total, Is.Zero);
        Assert.That(session.Recent, Is.Empty);
        Assert.That(session.ErrorMeter.Count, Is.Zero);
    }

    [TestCase(0), TestCase(2)]
    public void FreeRoamExitAcceptsTheNormalEarlyWindowRegardlessOfTransitionLength(int outBeats)
    {
        using var renderer = CreatePlayback(
            $$"""{"floor":1,"eventType":"FreeRoam","duration":8,"outTime":{{outBeats}}}""");
        var roam = Get<ImageDecorationTimeline>(renderer, "_imageDecorations").FreeRoam!;
        var grid = roam.AtFloor(1)!;
        var session = renderer.PlaySession;
        session.Start(Get<ManualTrack>(renderer, "_manualTrack"), 1, grid.Start);

        double move = grid.Start + grid.Beat;
        session.Advance(move, grid.Start, move, [new(move, true, 1)], 1, freeRoam: roam);
        Assert.That(grid.Current, Is.EqualTo(new Vector2i(1, 0)));
        Assert.That(session.Stats.Total, Is.Zero);

        double exit = grid.End - .125; // -45 degrees at 120 BPM: a valid VeryEarly.
        session.Advance(exit, move, exit, [new(exit, true, 2)], 1, freeRoam: roam);
        Assert.That(session.GetResult(2), Is.EqualTo(HitMargin.VeryEarly));
        Assert.That(session.Stats.Total, Is.EqualTo(1));
        Assert.That(grid.Current, Is.EqualTo(new Vector2i(1, 0)));
    }

    [TestCase(false), TestCase(true)]
    public void FreeRoamEntryAndEmptyGridTapsLeaveThePreviousJudgmentUntouched(bool noFail)
    {
        using var r = CreatePlayback(
            """{"floor":2,"eventType":"FreeRoam","duration":8,"size":[1,1],"outTime":2}""",
            """{"floor":2,"eventType":"Checkpoint"}""");
        var roam = Get<ImageDecorationTimeline>(r, "_imageDecorations").FreeRoam!;
        var region = roam.AtFloor(2)!;
        var track = Get<ManualTrack>(r, "_manualTrack");
        var session = r.PlaySession;
        session.NoFail = noFail;
        session.Start(track, 0, track.Entry(0));
        var observed = new List<HitRecord>();
        void Advance(double t, params PlayInput.KeyEvent[] inputs) =>
            session.Advance(t, session.Time, t, inputs, 1, observed.Add, roam);

        double first = track.Entry(1);
        Advance(first, new PlayInput.KeyEvent(first, true, 1));
        var last = session.LastHit;
        Assert.That(last?.Floor, Is.EqualTo(1));
        double accuracy = session.Stats.Accuracy;
        Advance(region.Start); // The entry tile is a marker, not a required tap or an Auto score.
        Assert.That(session.CurrentFloor, Is.EqualTo(2));
        Assert.That(session.CheckpointFloor, Is.EqualTo(2));
        double empty = region.Start + region.Beat;
        Advance(empty, new PlayInput.KeyEvent(empty, true, 2));
        double countdown = region.End - .5 * region.Beat; // Too early for the first ordinary note.
        Advance(countdown, new(countdown, true, 3), new(countdown, true, 4), new(countdown, true, 5));
        Assert.Multiple(() =>
        {
            Assert.That(session.GetResult(2), Is.Null);
            Assert.That(region.Current, Is.Null);
            Assert.That(session.Failed, Is.False);
            Assert.That(session.LastHit, Is.EqualTo(last));
            Assert.That(session.Recent, Has.Count.EqualTo(1));
            Assert.That(observed, Has.Count.EqualTo(1));
            Assert.That(session.Stats.Total, Is.EqualTo(1));
            Assert.That(session.Stats.Accuracy, Is.EqualTo(accuracy));
            Assert.That(session.ErrorMeter.Count, Is.EqualTo(1));
        });

        // A real early exit still scores in its ordinary window. Other taps at the same instant
        // must not spill into the following note while the grid's last beat is still playing.
        double early = region.End - .14;
        Advance(early, new(early, true, 6), new(early, true, 7), new(early, true, 8), new(early, true, 9));
        Assert.That(session.GetResult(3), Is.EqualTo(HitMargin.VeryEarly));
        Assert.That(session.Stats.Total, Is.EqualTo(2));
        Assert.That(session.ErrorMeter.Count, Is.EqualTo(2));
        Assert.That(observed.Select(hit => hit.Floor), Is.EqualTo(new[] { 1, 3 }));
        double next = track.Entry(4);
        Advance(next, new PlayInput.KeyEvent(next, true, 10));
        Assert.That(session.GetResult(4), Is.EqualTo(HitMargin.Perfect));
    }

    [Test]
    public void AdjacentFreeRoamEntriesNeedNoInputButTheNextOrdinaryTileCanStillBeMissed()
    {
        using var r = CreatePlayback(
            """{"floor":1,"eventType":"FreeRoam","duration":4}""",
            """{"floor":1,"eventType":"AutoPlayTiles","enabled":true}""",
            """{"floor":2,"eventType":"FreeRoam","duration":4}""",
            """{"floor":3,"eventType":"AutoPlayTiles","enabled":false}""");
        var track = Get<ManualTrack>(r, "_manualTrack");
        var session = r.PlaySession;
        session.Start(track, 0, track.Entry(0));
        session.Advance(track.Entry(3), session.Time, track.Entry(3), [], 1);
        Assert.That(session.CurrentFloor, Is.EqualTo(2));
        Assert.That(session.Stats.Total, Is.Zero);
        Assert.That(session.ErrorMeter.Count, Is.Zero);
        session.Advance(track.Entry(3) + 1, session.Time, track.Entry(3) + 1, [], 1);
        Assert.That(session.Failed, Is.True);
        Assert.That(session.GetResult(3), Is.EqualTo(HitMargin.Miss));
        Assert.That(session.Stats.Total, Is.EqualTo(1));
    }

    [TestCase(true), TestCase(false)]
    public void FreeRoamEntryDoesNotFakeAPerfectConditionInAutomaticPreview(bool batched)
    {
        using var r = CreatePlayback(
            """{"floor":1,"eventType":"SetConditionalEvents","perfectTag":"land"}""",
            """{"floor":1,"eventType":"MoveCamera","eventTag":"land","rotation":90}""",
            """{"floor":1,"eventType":"FreeRoam","duration":4}""");
        var times = Get<double[]>(r, "_entryTimes");
        var timeline = Get<ImageDecorationTimeline>(r, "_imageDecorations");
        var camera = Get<CameraTimeline>(r, "_cameraTimeline");
        timeline.TriggerAutomaticConditions(batched ? 0 : 1, 1, times);
        Assert.That(camera.Triggers.Active, Is.Empty);
        timeline.TriggerAutomaticConditions(2, 2, times);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(1));
    }

    [Test]
    public void LethalDecorationInsideFreeRoamCanEndTheAttemptWithoutAddingAMiss()
    {
        using var r = CreatePlayback("""{"floor":1,"eventType":"FreeRoam","duration":4}""");
        var track = Get<ManualTrack>(r, "_manualTrack");
        var session = r.PlaySession;
        session.Start(track, 1, track.Entry(1) + .1);
        Assert.That(session.FailByHitbox(), Is.True);
        Assert.That(session.FailedByHitbox, Is.True);
        Assert.That(session.Stats.Total, Is.Zero);
        Assert.That(session.LastHit, Is.Null);
        Assert.That(session.GetResult(2), Is.Null);
    }

    [TestCase(true), TestCase(false)]
    public void ReleasingAnOrdinaryHoldBeforeFreeRoamStillJudgesTheHold(bool early)
    {
        using var r = CreatePlayback(
            """{"floor":1,"eventType":"Hold","duration":1}""",
            """{"floor":2,"eventType":"FreeRoam","duration":4}""");
        var track = Get<ManualTrack>(r, "_manualTrack");
        var session = r.PlaySession;
        session.Start(track, 0, track.Entry(0));
        double hold = track.Entry(1), grid = track.Entry(2);
        session.Advance(hold, session.Time, hold, [new(hold, true, 1)], 1);
        Assert.That(session.Holding, Is.True);
        double release = early ? hold + .05 : grid - .01;
        session.Advance(grid, hold, grid, [new(release, false, 1)], 1);
        Assert.That(session.Failed, Is.EqualTo(early));
        Assert.That(session.Holding, Is.False);
        Assert.That(session.GetResult(2), Is.Null);
        Assert.That(session.LastHit?.Floor, Is.EqualTo(1));
        Assert.That(session.Stats.Total, Is.EqualTo(early ? 2 : 1));
    }

    [TestCase(false), TestCase(true)]
    public void FreeRoamExitCameraFollowsTheOptionEvenWithAnAuthoredCameraZoom(bool outCam)
    {
        using var r = CreatePlayback(
            $$"""{"floor":1,"eventType":"FreeRoam","duration":6,"outTime":2,"outEase":"Linear","outCam":{{outCam.ToString().ToLowerInvariant()}}}""",
            """{"floor":0,"eventType":"MoveCamera","zoom":200}""");
        var region = Get<ImageDecorationTimeline>(r, "_imageDecorations").FreeRoam!.AtFloor(1)!;
        r.SeekForOfflineRender((region.End + region.ExitStart) * .5);
        var floors = Get<List<SharpFAI.Framework.Floor>>(r, "_floors");
        var expected = floors[outCam ? 2 : 1].position;
        Assert.That(r.Camera.Position.X, Is.EqualTo(expected.X).Within(.01));
        Assert.That(r.Camera.Position.Y, Is.EqualTo(expected.Y).Within(.01));
    }

    [Test]
    public void AutomaticExitDoesNotSuppressGridMovementAndCountdownEndsAtTheExit()
    {
        using var r = CreatePlayback(
            """{"floor":1,"eventType":"FreeRoam","duration":8,"outTime":2,"countdownTicks":3}""",
            """{"floor":2,"eventType":"AutoPlayTiles","enabled":true}""");
        var decorations = Get<ImageDecorationTimeline>(r, "_imageDecorations");
        var roam = decorations.FreeRoam!;
        var region = roam.AtFloor(1)!;
        var track = Get<ManualTrack>(r, "_manualTrack");
        var session = r.PlaySession;
        session.Start(track, 1, region.Start);
        double time = region.Start + region.Beat;
        session.Advance(time, region.Start, time, [new(time, true, (int)Keys.A)], 1, freeRoam: roam);
        Assert.That(region.Current, Is.EqualTo(new Vector2i(1, 0)));
        Assert.That(session.CurrentFloor, Is.EqualTo(1));
        Assert.That(region.CountdownAt(region.End - 3.01 * region.Beat), Is.Null);
        Assert.That(region.CountdownAt(region.End - 3 * region.Beat), Is.EqualTo("2"));
        Assert.That(region.CountdownAt(region.End - 1.5 * region.Beat), Is.EqualTo("1"));
        Assert.That(region.CountdownAt(region.End - region.Beat), Is.EqualTo("GO!"));
        Assert.That(region.CountdownAt(region.End), Is.Null);
        Assert.That(decorations.HudImages.Keys, Is.EquivalentTo(new[] { "2", "1", "GO!" }));
        session.Advance(region.End, time, region.End, [], 1, freeRoam: roam);
        Assert.That(session.GetResult(2), Is.EqualTo(HitMargin.Auto));
    }

    [TestCase(true, false, 2), TestCase(false, true, 2), TestCase(false, false, 0)]
    public void FreeRoamBeatAndCountdownCuesFollowChartTimeWithMainHitsMuted(bool on, bool off, int ticks)
    {
        var level = new SharpFAI.Serialization.Level(new Dictionary<string, object>
        {
            ["angleData"] = new JArray(0, 0, 0, 0),
            ["settings"] = new JObject { ["version"] = 19, ["bpm"] = 120, ["pitch"] = 150, ["hitsound"] = "None" },
            ["actions"] = new JArray(new JObject { ["floor"] = 1, ["eventType"] = "FreeRoam", ["duration"] = 4,
                ["hitsoundOnBeats"] = on ? "Kick" : "None", ["hitsoundOffBeats"] = off ? "Hat" : "None", ["countdownTicks"] = ticks }),
        });
        var floors = level.CreateFloors();
        var timing = LevelRenderer.BuildTimeline(level, floors);
        var audio = LevelRenderer.BuildAudio(level, Path.Combine(Path.GetTempPath(), "cue-test.adofai"), floors, timing, LevelPlaybackSettings.Read(level));
        if (ticks == 0 && !on && !off)
        {
            Assert.That(audio.Hitsound, Is.Null);
            return;
        }
        double start = timing.EntryTimes[1], end = timing.EntryTimes[2], beat = .5, pitch = 1.5;
        List<EventSoundMix.Voice> expected = [];
        for (int i = 0; i < 4 - ticks; i++)
        {
            if (on) Add("Kick", (start + i * beat) / pitch, .8f);
            if (off) Add("Hat", (start + (i + .5) * beat) / pitch, .7f);
        }
        for (int i = ticks; i > 0; i--) Add("Hat", (end - i * beat) / pitch, 1);
        var reference = EventSoundMix.Create(new(expected));
        if (reference is null) Assert.That(audio.Hitsound, Is.Null);
        else Assert.That(audio.Hitsound?.ReadPcm().AsSpan().SequenceEqual(reference.ReadPcm()), Is.True);
        void Add(string name, double time, float gain)
        {
            if (EventSoundMix.Voice.At(EventSoundBank.BuiltIn(name), time, .85f * gain) is { } v) expected.Add(v);
        }
    }
}
