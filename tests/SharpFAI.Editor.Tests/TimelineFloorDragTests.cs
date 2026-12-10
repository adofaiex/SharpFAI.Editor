using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Timing;
using SharpFAI.Player.Engine;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

public sealed class TimelineFloorDragTests
{
    [Test]
    public void SnapsToMeterGridAndInsertsBothBoundarySpeedsInOneUndo()
    {
        var document = Chart();
        document.SetTimeSignature(0, new TimeSignature(6, 8), 120);
        var before = Timing(document);
        var plan = document.PrepareTimelineFloorRetime(3, before, before.LevelDuration)!.Value;
        var clock = new EditorBeatClock(before.EntryTimes, before.SnapBpm, document.TimeSignatures);
        double expected = clock.TimeAt(1.5);
        double? preview = plan.Snap(expected + .03, clock, document.TimeSignatures);
        Assert.That(preview, Is.EqualTo(expected).Within(1e-8));
        Assert.That(document.ActionTokens, Is.Empty);

        int version = document.ChangeVersion;
        Assert.That(document.ApplyTimelineFloorRetime(plan, preview!.Value), Is.True);
        var after = Timing(document);
        Assert.Multiple(() =>
        {
            Assert.That(document.ChangeVersion, Is.EqualTo(version + 1));
            Assert.That(document.Events(2).Single().Value<string>("eventType"), Is.EqualTo("SetSpeed"));
            Assert.That(document.Events(3).Single().Value<string>("eventType"), Is.EqualTo("SetSpeed"));
            Assert.That(after.EntryTimes[2], Is.EqualTo(before.EntryTimes[2]).Within(1e-8));
            Assert.That(after.EntryTimes[3], Is.EqualTo(expected).Within(1e-8));
            Assert.That(after.FloorBpms[3], Is.EqualTo(before.FloorBpms[3]).Within(1e-8));
        });
        document.Undo();
        Assert.That(document.ActionTokens, Is.Empty);
        document.Redo();
        Assert.That(Timing(document).EntryTimes[3], Is.EqualTo(expected).Within(1e-8));
    }

    [Test]
    public void UpdatesBoundaryEventsAndPreservesLaterTempoWithAMultiplierAndPause()
    {
        var document = Chart();
        var previous = Speed(2, 1.5);
        var dragged = Speed(3, 2);
        document.Add(previous, decoration: false);
        document.Add(dragged, decoration: false);
        document.Add(JObject.Parse("""{"floor":2,"eventType":"Pause","duration":1}"""), decoration: false);
        var before = Timing(document);
        var plan = document.PrepareTimelineFloorRetime(3, before, before.LevelDuration)!.Value;
        double target = before.EntryTimes[2] + .25;

        Assert.That(document.ApplyTimelineFloorRetime(plan, target), Is.True);
        var after = Timing(document);
        Assert.Multiple(() =>
        {
            Assert.That(document.ActionsOfType("SetSpeed"), Is.EqualTo(new[] { previous, dragged }));
            Assert.That(after.EntryTimes[3], Is.EqualTo(target).Within(1e-8));
            Assert.That(after.FloorBpms[3], Is.EqualTo(360).Within(1e-8));
            Assert.That(after.EntryTimes[4] - after.EntryTimes[3],
                Is.EqualTo(before.EntryTimes[4] - before.EntryTimes[3]).Within(1e-8));
        });
        document.Undo();
        Assert.That(previous.Value<string>("speedType"), Is.EqualTo("Multiplier"));
        Assert.That(dragged.Value<string>("speedType"), Is.EqualTo("Multiplier"));
        Assert.That(previous.ContainsKey("beatsPerMinute"), Is.False);
        Assert.That(Timing(document).EntryTimes[3], Is.EqualTo(before.EntryTimes[3]).Within(1e-8));
    }

    [Test]
    public void RejectsOpeningFloorsMidspinsAndInteriorTempoChanges()
    {
        var document = Chart();
        document.InsertTiles(4, [999]);
        var speed = Speed(7, 2);
        speed["angleOffset"] = 90;
        document.Add(speed, decoration: false);
        var timing = Timing(document);
        foreach (int floor in new[] { 0, 1, 4, 5, 7, 8 })
            Assert.That(document.PrepareTimelineFloorRetime(floor, timing, timing.LevelDuration), Is.Null, $"floor {floor}");
    }

    [Test]
    public void RejectsNeighborTimesUnchangedDropsAndStalePreviews()
    {
        var document = Chart();
        var timing = Timing(document);
        var plan = document.PrepareTimelineFloorRetime(3, timing, timing.LevelDuration)!.Value;
        foreach (double target in new[] { timing.EntryTimes[2], timing.EntryTimes[3], timing.EntryTimes[4] })
            Assert.That(document.ApplyTimelineFloorRetime(plan, target), Is.False);
        document.SetTimeSignature(0, new TimeSignature(6, 8));
        Assert.That(document.ApplyTimelineFloorRetime(plan, timing.EntryTimes[2] + .25), Is.False);
        Assert.That(document.ActionTokens, Is.Empty);
    }

    [Test]
    public void FreeformRetimeKeepsTheFloorStrictlyBetweenItsNeighbors()
    {
        var document = Chart();
        var timing = Timing(document);
        var plan = document.PrepareTimelineFloorRetime(3, timing, timing.LevelDuration)!.Value;

        Assert.That(plan.Free(plan.PreviousTime - 10), Is.EqualTo(plan.PreviousTime + TimelineFloorRetime.TimeTolerance * 2)
            .Within(1e-12));
        Assert.That(plan.Free(plan.NextTime!.Value + 10), Is.EqualTo(plan.NextTime.Value - TimelineFloorRetime.TimeTolerance * 2)
            .Within(1e-12));
    }

    [Test]
    public void FreeformRetimeDoesNotSnapToTheBeatGrid()
    {
        var document = Chart();
        var timing = Timing(document);
        var plan = document.PrepareTimelineFloorRetime(3, timing, timing.LevelDuration)!.Value;
        double pointer = plan.OriginalTime + .037;

        Assert.That(plan.Free(pointer), Is.EqualTo(pointer).Within(1e-12));
    }

    private static EditorDocument Chart()
    {
        var document = new EditorDocument();
        document.Set(document.Settings, "bpm", 120);
        document.Set(document.Settings, "countdownTicks", 1);
        document.Set(document.Settings, "separateCountdownTime", false);
        document.Set(document.Settings, "offset", 0);
        return document;
    }

    private static JObject Speed(int floor, double multiplier) => new()
    {
        ["floor"] = floor, ["eventType"] = "SetSpeed", ["speedType"] = "Multiplier", ["bpmMultiplier"] = multiplier,
    };

    private static LevelRenderer.PlaybackTimeline Timing(EditorDocument document)
    {
        var chart = document.SnapshotForPlayback();
        var floors = chart.CreateFloors(default, usePositionTrack: false, calculateLegacyEntryTimes: false);
        return LevelRenderer.BuildTimeline(chart, floors, coreEvents: FloorCoreEvents.Read(chart), editor: true);
    }
}
