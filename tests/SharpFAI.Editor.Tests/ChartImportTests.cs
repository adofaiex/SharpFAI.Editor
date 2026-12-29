using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;

namespace SharpFAI.Editor.Tests;

public sealed class ChartImportTests
{
    private DirectoryInfo _folder = null!;
    private string Source => Path.Combine(_folder.FullName, "source", "other.adofai");
    private string Destination => Path.Combine(_folder.FullName, "dest", "level.adofai");

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("sharpfai-import-");
        _folder.CreateSubdirectory("source");
        _folder.CreateSubdirectory("dest");
    }

    [TearDown]
    public void TearDown() => _folder.Delete(true);

    private EditorDocument Target(bool branch = false) => EditorDocument.FromRoot(Destination, JObject.Parse("""
        {"angleData":[0,90,90,180],"settings":{"songFilename":"keep.ogg","bpm":135,"version":19},
         "actions":[{"floor":2,"eventType":"Bookmark"},{"floor":3,"eventType":"MoveTrack","startTile":[4,"Start"]}],
         "decorations":[]}
        """), branch);

    [Test]
    public void ImportAnchorsZeroShiftsBothSetsOfReferencesAndUndoesAsOneEdit()
    {
        File.WriteAllText(Source, """
            {"angleData":[45,999,180],"settings":{"bpm":100,"songFilename":"other.ogg","version":19},
             "actions":[{"floor":0,"eventType":"SetSpeed","beatsPerMinute":150},
                        {"floor":1,"eventType":"MoveTrack","startTile":[0,"Start"],"endTile":[0,"End"]},
                        {"floor":2,"eventType":"Twirl"},
                        {"floor":3,"eventType":"PositionTrack","relativeTo":[1,"Start"]}],
             "decorations":[{"eventType":"AddDecoration","floor":0,"relativeTo":"Global","decorationImage":"tile.png"},
                            {"eventType":"AddText","floor":2,"relativeTo":"Tile","decText":"test"}],
             "sharpFaiMods":{"formatVersion":1,"events":[{"id":"old","type":"test","anchor":{"floor":2},"payload":{"x":1}}]}}
            """);
        File.WriteAllText(Path.Combine(_folder.FullName, "source", "tile.png"), "imported");
        File.WriteAllText(Path.Combine(_folder.FullName, "dest", "tile.png"), "existing");
        File.WriteAllText(Path.Combine(_folder.FullName, "source", "other.ogg"), "unused");
        var target = Target();
        var before = target.SnapshotForPlayback().root;
        Assert.That(target.ImportChart(Source, 2), Is.EqualTo(5));
        var after = target.SnapshotForPlayback().root;
        Assert.That(after["angleData"]!.Values<double>(), Is.EqualTo(new double[] { 0, 90, 45, 999, 180, 90, 180 }));
        Assert.That(JToken.DeepEquals(before["settings"], after["settings"]), Is.True);
        Assert.That(target.Events(2).Select(EditorDocument.Type), Is.EqualTo(new[] { "Bookmark", "SetSpeed" }));
        Assert.That(target.Events(3).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        Assert.That(target.Events(3).Single()["endTile"]![0]!.Value<int>(), Is.EqualTo(-2));
        Assert.That(EditorDocument.Type(target.Events(4).Single()), Is.EqualTo("Twirl"));
        Assert.That(target.Events(5).Single()["relativeTo"]![0]!.Value<int>(), Is.EqualTo(3));
        Assert.That(target.Events(6).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(7));
        Assert.That(target.Decorations.OfType<JObject>().Select(EditorDocument.Floor), Is.EqualTo(new[] { 2, 4 }));
        Assert.That(target.ModEvents![0]!["anchor"]!["floor"]!.Value<int>(), Is.EqualTo(4));
        Assert.That(target.ModEvents[0]!["id"]!.Value<string>(), Is.Not.EqualTo("old"));
        string asset = target.Decorations[0]!["decorationImage"]!.Value<string>()!;
        Assert.That(File.ReadAllText(Path.Combine(_folder.FullName, "dest", asset)), Is.EqualTo("imported"));
        Assert.That(File.ReadAllText(Path.Combine(_folder.FullName, "dest", "tile.png")), Is.EqualTo("existing"));
        Assert.That(Directory.GetFiles(Path.GetDirectoryName(Destination)!, "*.ogg", SearchOption.AllDirectories), Is.Empty);
        target.Undo();
        Assert.That(JToken.DeepEquals(target.SnapshotForPlayback().root, before), Is.True);
        Assert.That(target.Modified, Is.False);
        target.Redo();
        Assert.That(JToken.DeepEquals(target.SnapshotForPlayback().root, after), Is.True);
        target.Save(Destination);
        var reopened = new EditorDocument(Destination);
        Assert.That(reopened.LastFloor, Is.EqualTo(7));
        Assert.That(EditorDocument.Type(reopened.Events(4).Single()), Is.EqualTo("Twirl"));
    }

    [TestCase(0)]
    [TestCase(4)]
    public void SingleTileAndLastEventAreInsertedEvenAtChartBoundaries(int anchor)
    {
        File.WriteAllText(Source, """
            {"angleData":[180],"actions":[{"eventType":"Twirl","floor":1},{"eventType":"Twirl","floor":1}]}
            """);
        var document = Target();
        Assert.That(document.ImportChart(Source, anchor), Is.EqualTo(anchor + 1));
        Assert.That(document.LastFloor, Is.EqualTo(5));
        Assert.That(document.ModViewAngle(anchor + 1), Is.EqualTo(180));
        Assert.That(EditorDocument.Type(document.Events(anchor + 1).Single()), Is.EqualTo("Twirl"));
    }

    [Test]
    public void LegacyPathImportsOnBranchWithTimingEventsOnly()
    {
        File.WriteAllText(Source, """
            {"pathData":"RU","actions":[{"floor":1,"eventType":"Twirl"},{"floor":2,"eventType":"MoveCamera"}],
             "decorations":[{"floor":1,"eventType":"AddDecoration"}]}
            """);
        var branch = Target(branch: true);
        Assert.That(branch.ImportChart(Source, 4), Is.EqualTo(6));
        Assert.That(EditorDocument.Type(branch.Events(5).Single()), Is.EqualTo("Twirl"));
        Assert.That(branch.Events(6), Is.Empty);
        Assert.That(branch.Decorations, Is.Empty);
    }

    [Test]
    public void ImportedReferencesUseImportedEndTileRelativeToTheAnchor()
    {
        File.WriteAllText(Source, """
            {"angleData":[90,180,270,0],"actions":[
              {"floor":1,"eventType":"MoveTrack","startTile":[1,"Start"],"endTile":[0,"End"]},
              {"floor":2,"eventType":"PositionTrack","relativeTo":[-1,"End"]}]}
            """);
        var document = Target();
        Assert.That(document.ImportChart(Source, 2), Is.EqualTo(6));
        Assert.That(document.Events(3).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(3));
        Assert.That(document.Events(3).Single()["endTile"]![0]!.Value<int>(), Is.EqualTo(-2));
        Assert.That(document.Events(4).Single()["relativeTo"]![0]!.Value<int>(), Is.EqualTo(-3));
        Assert.That(document.Events(7).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(8));
        document.Undo();
        Assert.That(document.Events(3).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(4));
    }

    [Test]
    public void EventsOnlyImportDoesNotChangeBrickCountOrStartWithMidspin()
    {
        File.WriteAllText(Source, """
            {"angleData":[],"actions":[{"floor":0,"eventType":"SetSpeed","beatsPerMinute":240}]}
            """);
        var document = Target();
        Assert.That(document.ImportChart(Source, 2), Is.EqualTo(2));
        Assert.That(document.LastFloor, Is.EqualTo(4));
        Assert.That(EditorDocument.Type(document.Events(2).Last()), Is.EqualTo("SetSpeed"));
        document.Undo();
        Assert.That(document.CanUndo, Is.False);
        File.WriteAllText(Source, """{"angleData":[999,0]}""");
        Assert.Throws<InvalidDataException>(() => document.ImportChart(Source, 0));
        Assert.That(document.LastFloor, Is.EqualTo(4));
        Assert.That(document.CanUndo, Is.False);
    }

    [Test]
    public void InvalidEventAnchorOrNegativeStartReferenceDoesNotPartiallyImport()
    {
        var document = Target();
        var before = document.SnapshotForPlayback().root;
        File.WriteAllText(Source, """
            {"angleData":[90],"actions":[{"floor":2,"eventType":"Twirl"}]}
            """);
        Assert.Throws<InvalidDataException>(() => document.ImportChart(Source, 2));
        Assert.That(JToken.DeepEquals(document.SnapshotForPlayback().root, before), Is.True);
        Assert.That(document.CanUndo, Is.False);
        File.WriteAllText(Source, """
            {"angleData":[90],"actions":[{"floor":0,"eventType":"MoveTrack","startTile":[-1,"Start"]}]}
            """);
        Assert.Throws<InvalidDataException>(() => document.ImportChart(Source, 2));
        Assert.That(JToken.DeepEquals(document.SnapshotForPlayback().root, before), Is.True);
        Assert.That(document.CanUndo, Is.False);
    }

    [TestCase("{}")]
    [TestCase("{\"angleData\":[0],\"actions\":[42]}")]
    public void InvalidInputLeavesChartAndHistoryUntouched(string json)
    {
        var document = Target();
        var before = document.SnapshotForPlayback().root;
        File.WriteAllText(Source, json);
        Assert.Throws<InvalidDataException>(() => document.ImportChart(Source, 1));
        Assert.That(JToken.DeepEquals(document.SnapshotForPlayback().root, before), Is.True);
        Assert.That(document.CanUndo, Is.False);
    }
}
