using System.Text.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.ModApi;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class BranchEventRulesTests
{
    [TestCaseSource(typeof(FloorTimingEvents), nameof(FloorTimingEvents.Names))]
    public void TimingEventsCanBeAddedAndReadByBothTimingPaths(string type)
    {
        JObject source = BranchCompositionTests.MainChart();
        source["angleData"] = new JArray(0, 90, 180, 45);
        var document = EditorDocument.CreateBranchDocument(null, source);
        JObject action = new EditorCatalog(null).Create(type, 1);
        if (type == "FreeRoam") action["duration"] = 8;
        if (type == "Hold") action["duration"] = 2;
        if (type == "MultiPlanet") action["planets"] = "ThreePlanets";

        var original = FloorTimingCalculator.Calculate(document.SnapshotForPlayback()).Select(floor => floor.EntryTime).ToArray();
        Assert.That(document.Add(action, decoration: false), Is.True);
        var level = document.SnapshotForPlayback();
        var timings = FloorTimingCalculator.Calculate(level).Select(floor => floor.EntryTime).ToArray();
        var prepared = FloorTimingCalculator.Calculate(level, FloorCoreEvents.Read(level)).Select(floor => floor.EntryTime);
        Assert.That(timings, Is.Not.EqualTo(original), type);
        Assert.That(prepared, Is.EqualTo(timings).Within(1e-9));
    }

    [TestCase("MoveCamera")]
    [TestCase("PositionTrack")]
    [TestCase("ScaleRadius")]
    [TestCase("Bookmark")]
    [TestCase("Checkpoint")]
    [TestCase("PlaySound")]
    public void NonTimingEventsCanBeAddedToMainButNotToBranch(string type)
    {
        var root = BranchCompositionTests.MainChart();
        var branch = EditorDocument.CreateBranchDocument(null, root);
        var main = EditorDocument.FromRoot(null, root);
        JObject action = Event(type, 1);

        Assert.That(branch.Add(action, decoration: false), Is.False);
        branch.PasteEvents(1, [action], decoration: false);
        Assert.That(branch.Events(1), Is.Empty);
        Assert.That(branch.Modified, Is.False);
        Assert.That(main.Add(action, decoration: false), Is.True);
    }

    [Test]
    public void PastingOntoABranchFiltersClipboardAndPreservesExistingNonTimingEvents()
    {
        JObject source = BranchCompositionTests.MainChart();
        source["actions"] = new JArray(Event("MoveCamera", 1), Event("Twirl", 1));
        var branch = EditorDocument.CreateBranchDocument(null, source);
        JObject camera = Event("MoveCamera", 0);
        JObject decoration = Event("AddText", 0);
        var clipboard = new EditorDocument.TileClipboard([0], [camera], [decoration], 0, 2);

        Assert.That(branch.PasteTiles(1, 1, clipboard, includeDecorations: true), Is.Null);
        Assert.That(branch.Modified, Is.False);
        clipboard = clipboard with { Actions = [camera, Event("SetSpeed", 0)] };
        Assert.That(branch.PasteTiles(1, 1, clipboard, includeDecorations: true), Is.EqualTo(1));
        Assert.That(branch.Events(1).Select(EditorDocument.Type), Is.EqualTo(new[] { "MoveCamera", "SetSpeed" }));
        Assert.That(branch.Decorations, Is.Empty);

        clipboard = clipboard with { Angles = [0, 90], Actions = [camera, Event("Pause", 1)] };
        Assert.That(branch.PasteTiles(2, 3, clipboard, includeDecorations: true), Is.EqualTo(3));
        Assert.That(branch.Events(2), Is.Empty);
        Assert.That(branch.Events(3).Select(EditorDocument.Type), Is.EqualTo(new[] { "Pause" }));
        Assert.That(branch.Decorations, Is.Empty);
    }

    [Test]
    public void BranchStagingRejectsNonTimingModOperationsAndDirectDecorations()
    {
        var branch = EditorDocument.CreateBranchDocument(null, BranchCompositionTests.MainChart());
        var fields = JsonSerializer.SerializeToElement(new { });
        ChartRevision revision = branch.ModRevision;
        Assert.That(branch.ApplyModEdits(revision,
            new("Mixed changes", [new AddChartEvent(0, "SetSpeed", fields), new AddChartEvent(1, "MoveCamera", fields)])),
            Is.EqualTo(EditResult.Invalid));
        Assert.That(branch.ApplyModEdits(revision, new("Add decoration", [new AddChartDecoration(1, "AddText", fields)])),
            Is.EqualTo(EditResult.Invalid));
        Assert.That(branch.Add(Event("AddText", 1), decoration: true), Is.False);
        branch.AddModEvent("example:event", new CustomEventSchema("Title", 1, []), 1);
        branch.PasteDecorations([Event("AddText", 1)]);
        branch.PasteDecorationsOnTiles([Event("AddText", 1)], 1, 1);
        branch.PasteEvents(1, [Event("AddText", 1)], decoration: true);
        Assert.That(branch.Modified, Is.False);
        Assert.That(branch.ModEvents, Is.Null);
        Assert.That(branch.Events(0), Is.Empty);
        Assert.That(branch.Decorations, Is.Empty);

        Assert.That(branch.ApplyModEdits(revision, new("Set branch tempo", [new AddChartEvent(0, "SetSpeed", fields)])),
            Is.EqualTo(EditResult.Applied));
        Assert.That(branch.Events(0).Select(EditorDocument.Type), Is.EqualTo(new[] { "SetSpeed" }));
    }

    private static JObject Event(string type, int floor) => new() { ["floor"] = floor, ["eventType"] = type };
}
