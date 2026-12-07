using Newtonsoft.Json.Linq;
using SharpFAI.Framework;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Serialization;

namespace SharpFAI.Player.Tests;

public sealed class TestTimedEventSchedule
{
    // Reference: ADOFAI_Stable/scnGame.cs, RepeatEvents expansion in ApplyEventsToFloors.
    // Its Split(" ") retains empty tags, and a nonpositive interval takes the floor-repeat branch.
    private static readonly double[] Entries = [0, .5, 1, 1.25, 1.5, 2.5];
    private static readonly double[] Bpms = [120, 120, 240, 240, 60, 60];

    [TestCase(null, null)]
    [TestCase("", "")]
    [TestCase("", "named ")]
    [TestCase("named ", "")]
    [TestCase("named  other", "")]
    public void EmptyTagsMatchUntaggedEventsLikeTheOriginal(string? repeatTag, string? eventTag)
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = eventTag },
            new RepeatEvents { Floor = 1, Tag = repeatTag, Repetitions = 2, Interval = 1 });

        Assert.That(schedule.Select(entry => entry.Timing.Start), Is.EqualTo(new[] { .5, 1, 1.5 }));
    }

    [TestCase("a b", 1)]
    [TestCase("b a", 2)]
    [TestCase(" a", 3)]
    public void FirstMatchingEventTagChoosesTheRepeatDefinition(string eventTag, int repeatedCount)
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = eventTag },
            new RepeatEvents { Floor = 1, Tag = "a", Repetitions = 1, Interval = 1 },
            new RepeatEvents { Floor = 1, Tag = "b", Repetitions = 2, Interval = 1 },
            new RepeatEvents { Floor = 1, Tag = "", Repetitions = 3, Interval = 1 });

        Assert.That(schedule, Has.Length.EqualTo(repeatedCount + 1));
    }

    [Test]
    public void LastActiveDefinitionWinsPerTagOnTheSameFloor()
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = "a" },
            new RepeatEvents { Floor = 1, Tag = "a b", Repetitions = 1, Interval = 1 },
            new RepeatEvents { Floor = 1, Tag = "a", Repetitions = 2, Interval = .5f },
            new RepeatEvents { Floor = 1, Tag = "a", Repetitions = 8, Interval = 1, Active = false },
            new RepeatEvents { Floor = 2, Tag = "a", Repetitions = 9, Interval = 1 });

        Assert.That(schedule.Select(entry => entry.Timing.Start), Is.EqualTo(new[] { .5, .75, 1 }));
    }

    [TestCase(0f)]
    [TestCase(-1f)]
    public void NonpositiveBeatIntervalUsesFloorStepsLikeTheOriginal(float interval)
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = "a" },
            new RepeatEvents
            {
                Floor = 1, Tag = "a", RepeatType = "Beat", Repetitions = 2, Interval = interval,
                GapLength = 2, ExecuteOnCurrentFloor = true,
            });

        Assert.That(schedule.Select(entry => entry.Anchor), Is.EqualTo(new[] { 1, 3, 5 }));
        Assert.That(schedule.Select(entry => entry.Timing.Start), Is.EqualTo(new[] { .5, 1.25, 2.5 }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ZeroFloorGapRepeatsOnTheSameFloor(bool current)
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = "a" },
            new RepeatEvents
            {
                Floor = 1, Tag = "a", RepeatType = "Floor", FloorCount = 2,
                GapLength = 0, ExecuteOnCurrentFloor = current,
            });

        Assert.That(schedule.Select(entry => entry.Anchor), Is.EqualTo(new[] { 1, 1, 1 }));
        Assert.That(schedule.Select(entry => entry.Timing.Start), Is.EqualTo(new[] { .5, .5, .5 }));
    }

    [TestCase(false, new[] { 1, 1, 1 }, new[] { .75, 1.75, 2.75 }, new[] { 1d, 1, 1 })]
    [TestCase(true, new[] { 1, 3, 5 }, new[] { .75, 1.375, 3 }, new[] { 1d, .5, 2 })]
    public void FloorRepeatsUseOriginalBeatDistanceOrCurrentFloorBpm(bool current, int[] anchors,
        double[] starts, double[] durations)
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = "a", AngleOffset = 90, Duration = 2 },
            new RepeatEvents
            {
                Floor = 1, Tag = "a", RepeatType = "Floor", FloorCount = 2,
                GapLength = 2, ExecuteOnCurrentFloor = current,
            });

        Assert.That(schedule.Select(entry => entry.Anchor), Is.EqualTo(anchors));
        Assert.That(schedule.Select(entry => entry.Timing.Start), Is.EqualTo(starts));
        Assert.That(schedule.Select(entry => entry.Timing.Duration), Is.EqualTo(durations));
    }

    [TestCase("Beat", 5)]
    [TestCase("Floor", 1)]
    public void OnlyFloorRepeatsStopAtTheEndOfTheTrack(string mode, int expectedCount)
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 5, EventTag = "a" },
            new RepeatEvents
            {
                Floor = 5, Tag = "a", RepeatType = mode, Repetitions = 4, Interval = 2,
                FloorCount = 4, GapLength = 1, ExecuteOnCurrentFloor = true,
            });

        Assert.That(schedule, Has.Length.EqualTo(expectedCount));
        Assert.That(schedule.Select(entry => entry.Anchor), Is.All.EqualTo(5));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NumericFloorRepeatModeUsesFloorCountAndAnchors(bool editor)
    {
        var root = JObject.Parse("""
            {"settings":{"version":19,"bpm":120},"angleData":[0,0,0,0,0],"actions":[
              {"floor":1,"eventType":"MoveCamera","eventTag":"camera"},
              {"floor":1,"eventType":"RepeatEvents","repeatType":1,"repetitions":4,
               "floorCount":2,"interval":10,"gapLength":2,"executeOnCurrentFloor":true,"tag":"camera"}
            ]}
            """);
        var level = new Level(root.Properties().ToDictionary(item => item.Name, item => (object)item.Value));
        var events = editor ? PlaybackEventBinder.BindForEditor(level) : PlaybackEventBinder.BindForPlayback(level);
        Floor[] floors = Entries.Select(_ => new Floor(0, 180, default)).ToArray();
        var schedule = TimedEventSchedule.Build<MoveCameraEvent>(events, floors, Entries, Bpms);

        Assert.That(schedule.Select(entry => entry.Anchor), Is.EqualTo(new[] { 1, 3, 5 }));
        Assert.That(schedule.Select(entry => entry.Timing.Start), Is.EqualTo(new[] { .5, 1.25, 2.5 }));
    }

    [Test]
    public void ConditionalEventsOnlyRegisterTheirOriginalOccurrence()
    {
        var schedule = Schedule(new MoveCameraEvent { Floor = 1, EventTag = "a" },
            new RepeatEvents { Floor = 1, Tag = "a", Repetitions = 4, Interval = 1 },
            new ConditionalDecorationEvent { Floor = 1, Perfect = "a" });

        Assert.That(schedule, Has.Length.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UntaggedFloorRepeatsMoveTheTrackAtEveryRepeatedAnchor(bool editor)
    {
        var root = JObject.Parse("""
            {"settings":{"version":19,"bpm":120},"angleData":[0,0,0,0,0],"actions":[
              {"floor":1,"eventType":"MoveTrack","eventTag":"","positionOffset":[1,0]},
              {"floor":1,"eventType":"RepeatEvents","repeatType":"Floor","floorCount":2,
               "gapLength":1,"executeOnCurrentFloor":true,"tag":""}
            ]}
            """);
        var level = new Level(root.Properties().ToDictionary(item => item.Name, item => (object)item.Value));
        var events = editor ? PlaybackEventBinder.BindForEditor(level) : PlaybackEventBinder.BindForPlayback(level);
        Floor[] floors = Enumerable.Range(0, 5).Select(_ => new Floor(0, 180, default)).ToArray();
        var states = FloorTrackStateResolver.Resolve(level, floors, events, false);
        var timeline = new RuntimeTrackTimeline(events, floors, states, [0, .5, 1, 1.5, 2], 1,
            floorBpms: [120, 120, 120, 120, 120]);

        timeline.Advance(1.5);
        Assert.That(timeline.TransformAt(1, 1.5, false).Transform.Offset.X, Is.EqualTo(Floor.length * 2));
        Assert.That(timeline.TransformAt(2, 1.5, false).Transform.Offset.X, Is.EqualTo(Floor.length * 2));
        Assert.That(timeline.TransformAt(3, 1.5, false).Transform.Offset.X, Is.EqualTo(Floor.length * 2));
        Assert.That(timeline.TransformAt(4, 1.5, false).Transform.Offset.X, Is.Zero);
        timeline.Advance(.75);
        Assert.That(timeline.TransformAt(2, .75, false).Transform.Offset.X, Is.Zero);
    }

    private static ScheduledEvent<MoveCameraEvent>[] Schedule(MoveCameraEvent effect, params PlaybackEvent[] controls)
    {
        Floor[] floors = Entries.Select(_ => new Floor(0, 180, default)).ToArray();
        return TimedEventSchedule.Build<MoveCameraEvent>([effect, .. controls], floors, Entries, Bpms);
    }
}
