using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor;
using SharpFAI.Editor.Canvas;
using SharpFAI.Editor.Chart;
using SharpFAI.Player.Engine;
using SharpFAI.Framework;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class TrackEditingRegressionTests
{
    private static EditorDocument Chart(int length = 6)
    {
        EditorDocument document = new();
        if (document.LastFloor > 0) document.DeleteTiles(1, document.LastFloor);
        document.InsertTiles(0, Enumerable.Repeat(0d, length).ToArray());
        return document;
    }

    private static JObject Add(EditorDocument document, int floor, string start, string end)
    {
        document.PasteEvents(floor, [new JObject
        {
            ["eventType"] = "MoveTrack", ["startTile"] = JArray.Parse(start), ["endTile"] = JArray.Parse(end),
        }], false);
        return document.Events(floor).Last();
    }

    private static string State(EditorDocument document) => document.SnapshotForPlayback().root.ToString();

    [Test]
    public void TileRotationTransformsTheThreeSupportedEventPositionsInOneUndo()
    {
        var document = Chart();
        document.PasteEvents(2, [JObject.Parse("{eventType:'PositionTrack', positionOffset:[1,2]}"),
            JObject.Parse("{eventType:'MoveTrack', positionOffset:[3,4]}"),
            JObject.Parse("{eventType:'MoveCamera', position:[5,6], zoom:120}"),
            JObject.Parse("{eventType:'MoveDecorations', positionOffset:[7,8]}")], false);
        document.PasteEvents(4, [JObject.Parse("{eventType:'MoveCamera', position:[9,10]}")], false);
        string before = State(document);

        var rotation = new TrackTransform(90);
        document.TransformTiles(2, 3, rotation.Angle, rotation);

        Assert.That(document.IncomingAngle(2), Is.EqualTo(90));
        var events = document.Events(2);
        Assert.That(events[0]["positionOffset"]!.Values<double>(), Is.EqualTo(new[] { -2d, 1d }));
        Assert.That(events[1]["positionOffset"]!.Values<double>(), Is.EqualTo(new[] { -4d, 3d }));
        Assert.That(events[2]["position"]!.Values<double>(), Is.EqualTo(new[] { -6d, 5d }));
        Assert.That(events[2].Value<int>("zoom"), Is.EqualTo(120));
        Assert.That(events[3]["positionOffset"]!.Values<double>(), Is.EqualTo(new[] { 7d, 8d }));
        Assert.That(document.Events(4)[0]["position"]!.Values<double>(), Is.EqualTo(new[] { 9d, 10d }));

        string after = State(document);
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.Redo();
        Assert.That(State(document), Is.EqualTo(after));
    }

    [Test]
    public void FineRotationAndFlipsRespectMissingAxesAndTheSyncSwitch()
    {
        var document = Chart();
        document.PasteEvents(2, [JObject.Parse("{eventType:'MoveCamera', position:[2,null]}")], false);
        var move = document.Events(2).Single();
        var rotation = new TrackTransform(22.5);
        document.TransformTiles(2, 2, rotation.Angle);
        Assert.That(document.IncomingAngle(2), Is.EqualTo(22.5));
        Assert.That(JToken.DeepEquals(move["position"], JArray.Parse("[2,null]")), Is.True);

        var flip = TrackTransform.HorizontalFlip;
        document.TransformTiles(2, 2, flip.Angle, flip);
        Assert.That(document.IncomingAngle(2), Is.EqualTo(157.5));
        Assert.That(move["position"]![0]!.Value<double>(), Is.EqualTo(-2));
        Assert.That(move["position"]![1]!.Type, Is.EqualTo(JTokenType.Null));

        document.TransformTiles(2, 2, rotation.Angle, rotation);
        Assert.That(move["position"]![0]!.Value<double>(), Is.EqualTo(-2 * Math.Cos(Math.PI / 8)).Within(1e-9));
        Assert.That(move["position"]![1]!.Value<double>(), Is.EqualTo(-2 * Math.Sin(Math.PI / 8)).Within(1e-9));
    }

    [TestCase(1, 2, false, 1.25, 2.5)]
    [TestCase(1, 2, true, 0.5, 1)]
    [TestCase(1, 1, true, 0.5, 1)]
    [TestCase(1, 3, false, 1.25, 2.5)]
    [TestCase(3, 3, false, 0, 0)]
    public void SelectionTimingUsesStartingTempoAndTheOptionalEndpoint(int first, int last, bool excludeLast,
        double duration, double beats)
    {
        var stats = TrackSelectionStatistics.Calculate([-0.25, 0, 0.5, 1.25], [60, 120, 80, 80], first, last, excludeLast);
        Assert.That(stats, Is.Not.Null);
        Assert.That(stats!.Value.Duration, Is.EqualTo(duration));
        Assert.That(stats.Value.Beats, Is.EqualTo(beats));
        Assert.That(stats.Value.Angle, Is.EqualTo(beats * 180));
    }

    [Test]
    public void InsertRelocatesAbsoluteAndEndReferencesAndRestoresInOneUndo()
    {
        var document = Chart();
        var item = Add(document, 4, "[4, 'Start']", "[-1, 'End']");
        var relative = Add(document, 2, "[2, 'ThisTile']", "[0, 'End']");
        string before = State(document);
        document.InsertTiles(2, [45, 90]);
        Assert.That(EditorDocument.Floor(item), Is.EqualTo(6));
        Assert.That(item["startTile"]![0]!.Value<int>(), Is.EqualTo(6));
        Assert.That(item["endTile"]![0]!.Value<int>(), Is.EqualTo(-1));
        Assert.That(relative["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        string after = State(document);
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.Redo();
        Assert.That(State(document), Is.EqualTo(after));
    }

    [Test]
    public void EndAnchorPreservesTargetBeforeInsertion()
    {
        var document = Chart();
        var item = Add(document, 0, "[1, 'Start']", "[-5, 'End']");
        document.InsertTiles(3, [0, 0]);
        Assert.That(item["endTile"]![0]!.Value<int>(), Is.EqualTo(-7));
        Assert.That(item["startTile"]![0]!.Value<int>(), Is.EqualTo(1));
    }

    [Test]
    public void DeleteClampsRemovedTargetsToSuccessorAndPreservesUndoRedo()
    {
        var document = Chart();
        var item = Add(document, 6, "[3, 'Start']", "[-2, 'End']");
        var relative = Add(document, 1, "[2, 'ThisTile']", "[6, 'Start']");
        string before = State(document);
        document.DeleteTiles(2, 4);
        Assert.That(EditorDocument.Floor(item), Is.EqualTo(3));
        Assert.That(item["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        Assert.That(item["endTile"]![0]!.Value<int>(), Is.EqualTo(-1));
        Assert.That(relative["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        string after = State(document);
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.Redo();
        Assert.That(State(document), Is.EqualTo(after));
    }

    [Test]
    public void PasteRelocatesCopiedInternalReferencesAndUndoRestoresEverything()
    {
        var document = Chart();
        Add(document, 2, "[3, 'Start']", "[-3, 'End']");
        var clipboard = document.CopyTiles(2, 3);
        string before = State(document);
        document.PasteTiles(5, 5, clipboard, true);
        JObject copy = document.Events(6).Single();
        Assert.That(copy["startTile"]![0]!.Value<int>(), Is.EqualTo(7));
        Assert.That(copy["endTile"]![0]!.Value<int>(), Is.EqualTo(-1));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
    }

    [TestCase(0, true)]
    [TestCase(2, false)]
    [TestCase(2, true)]
    public void SingleTileCopyPastesContentsWithoutChangingTrack(int source, bool includeDecorations)
    {
        var document = Chart();
        Add(document, source, $"[{source}, 'Start']", "[-1, 'End']");
        document.PasteEvents(source, [JObject.Parse("{eventType:'AddDecoration',relativeTo:'Tile'}")], true);
        document.PasteEvents(source, [JObject.Parse("{eventType:'AddDecoration',relativeTo:'Global'}")], true);
        document.PasteEvents(4, [JObject.Parse("{eventType:'Twirl'}")], false);
        document.PasteEvents(5, [JObject.Parse("{eventType:'MoveCamera'}")], false);
        string before = State(document);
        var angles = document.SnapshotForPlayback().root["angleData"]!.DeepClone();

        Assert.That(document.PasteTiles(4, 4, document.CopyTiles(source, source), includeDecorations), Is.EqualTo(4));

        Assert.That(JToken.DeepEquals(document.SnapshotForPlayback().root["angleData"], angles), Is.True);
        var move = document.Events(4).Single();
        Assert.That(move["startTile"]![0]!.Value<int>(), Is.EqualTo(source));
        Assert.That(move["endTile"]![0]!.Value<int>(), Is.EqualTo(-1));
        Assert.That(document.Events(5).Single().Value<string>("eventType"), Is.EqualTo("MoveCamera"));
        Assert.That(document.Decorations.OfType<JObject>().Select(EditorDocument.Floor),
            Is.EqualTo(includeDecorations ? new[] { source, source, 4 } : new[] { source, source }));
        string after = State(document);
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.Redo();
        Assert.That(State(document), Is.EqualTo(after));
    }

    [Test]
    public void SingleTileCutMovesContentsWithoutDeletingATile()
    {
        var document = Chart();
        int version = document.ChangeVersion;
        Assert.That(document.PasteTiles(4, 4, document.CopyTiles(2, 2), true), Is.Null);
        Assert.That(document.ChangeVersion, Is.EqualTo(version));

        var moved = Add(document, 2, "[2, 'Start']", "[-1, 'End']");
        document.PasteEvents(2, [JObject.Parse("{eventType:'AddDecoration',relativeTo:'Tile'}")], true);
        string before = State(document);
        var cut = document.CopyTiles(2, 2);
        document.CutTileContents(2, document.Events(2), includeDecorations: true);
        Assert.That(document.Events(2), Is.Empty);
        Assert.That(document.Decorations, Is.Empty);
        document.PasteTiles(4, 4, cut, true);
        Assert.That(document.LastFloor, Is.EqualTo(6));
        Assert.That(document.Events(4).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        Assert.That(EditorDocument.Floor((JObject)document.Decorations.Single()), Is.EqualTo(4));
        document.Undo();
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        Assert.That(document.Events(2).Single(), Is.SameAs(moved));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SingleTileContentsRepeatAcrossTheSelection(bool overwrite)
    {
        var document = Chart();
        document.PasteEvents(6, [JObject.Parse("{eventType:'MoveCamera'}")], false);
        document.PasteEvents(6, [JObject.Parse("{eventType:'AddDecoration',relativeTo:'Tile'}")], true);
        for (int floor = 0; floor <= 2; floor++)
            document.PasteEvents(floor, [JObject.Parse("{eventType:'Twirl'}")], false);
        string before = State(document);

        var clipboard = document.CopyTiles(6, 6);
        if (overwrite)
            Assert.That(document.PasteTiles(0, 2, clipboard, includeDecorations: true), Is.EqualTo(2));
        else
            document.PasteTileContents(0, 2, clipboard, includeDecorations: false, overwrite: false);

        Assert.That(document.LastFloor, Is.EqualTo(6));
        Assert.That(document.Events(0).Select(EditorDocument.Type), Is.EqualTo(new[] { "Twirl" }));
        string[] expected = overwrite ? ["MoveCamera"] : ["Twirl", "MoveCamera"];
        Assert.That(document.Events(1).Select(EditorDocument.Type), Is.EqualTo(expected));
        Assert.That(document.Events(2).Select(EditorDocument.Type), Is.EqualTo(expected));
        Assert.That(document.Decorations.OfType<JObject>().Select(EditorDocument.Floor),
            Is.EqualTo(overwrite ? new[] { 6, 1, 2 } : new[] { 6 }));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
    }

    [Test]
    public void MultiTileEventPasteStartsAtTargetAndStopsAtTheEnd()
    {
        var document = Chart();
        document.PasteEvents(1, [JObject.Parse("{eventType:'Twirl'}")], false);
        document.PasteEvents(2, [JObject.Parse("{eventType:'MoveCamera'}")], false);
        document.PasteEvents(3, [JObject.Parse("{eventType:'Flash'}")], false);
        document.PasteEvents(5, [JObject.Parse("{eventType:'Twirl'}")], false);
        var clipboard = document.CopyTiles(1, 3);
        string before = State(document);
        document.PasteTileContents(4, 5, clipboard, includeDecorations: true, overwrite: false);
        Assert.That(State(document), Is.EqualTo(before));
        document.PasteTileContents(5, 5, clipboard, includeDecorations: true, overwrite: false);
        Assert.That(document.Events(5).Select(EditorDocument.Type), Is.EqualTo(new[] { "Twirl" }));
        Assert.That(document.Events(6).Select(EditorDocument.Type), Is.EqualTo(new[] { "MoveCamera" }));
        Assert.That(document.LastFloor, Is.EqualTo(6));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
    }

    [Test]
    public void MultiTilePasteReplacesARangeAsOneEditAndPreservesRedoTargets()
    {
        var document = Chart();
        document.TransformTiles(1, 1, _ => 90);
        document.TransformTiles(2, 2, _ => 45);
        Add(document, 1, "[2, 'Start']", "[-1, 'End']");
        document.PasteEvents(3, [JObject.Parse("{eventType:'Twirl'}")], false);
        document.PasteEvents(6, [JObject.Parse("{eventType:'MoveCamera'}")], false);
        var clipboard = document.CopyTiles(1, 2);
        string before = State(document);
        Assert.That(document.PasteTiles(0, 3, clipboard, includeDecorations: true), Is.Null);
        Assert.That(State(document), Is.EqualTo(before));
        Assert.That(document.PasteTiles(3, 5, clipboard, includeDecorations: true), Is.EqualTo(4));
        Assert.That(document.SnapshotForPlayback().root["angleData"]!.Values<double>(),
            Is.EqualTo(new[] { 90d, 45d, 90d, 45d, 0d }));
        var pasted = document.Events(3).Single();
        Assert.That(pasted.Value<string>("eventType"), Is.EqualTo("MoveTrack"));
        Assert.That(document.Events(5).Single().Value<string>("eventType"), Is.EqualTo("MoveCamera"));
        string after = State(document);
        document.Set(pasted, "angleOffset", new JValue(90));
        document.Undo();
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.Redo();
        Assert.That(State(document), Is.EqualTo(after));
        document.Redo();
        Assert.That(document.Events(3).Single().Value<int>("angleOffset"), Is.EqualTo(90));
    }

    [Test]
    public void BackwardsMultiTilePasteDoesNotDeleteTheSelectedRange()
    {
        var document = Chart();
        document.TransformTiles(1, 1, _ => 180);
        var clipboard = document.CopyTiles(1, 2);
        string before = State(document);

        Assert.That(document.PasteTiles(4, 5, clipboard, includeDecorations: true), Is.Null);
        Assert.That(State(document), Is.EqualTo(before));
    }

    [Test]
    public void SingleDragUpdatesExistingOffsetWithOneUndoAndPreservesFields()
    {
        var document = Chart();
        document.PasteEvents(2, [JObject.Parse("{eventType:'PositionTrack', positionOffset:[1,2], justThisTile:true, scale:[120,80]}")], false);
        string before = State(document);
        document.PositionTiles(2, 2, .5, -1);
        var item = document.Events(2).Single();
        Assert.That(item["positionOffset"]!.Values<double>(), Is.EqualTo(new[] { 1.5, 1d }));
        Assert.That(item["scale"]!.Values<int>(), Is.EqualTo(new[] { 120, 80 }));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
    }

    [Test]
    public void RangeDragAddsCompensationUnlessSelectionReachesLastFloor()
    {
        var document = Chart();
        string before = State(document);
        document.PositionTiles(1, 3, 2, -1);
        Assert.That(document.Events(1).Single()["justThisTile"]!.Value<bool>(), Is.False);
        Assert.That(document.Events(4).Single()["positionOffset"]!.Values<double>(), Is.EqualTo(new[] { -2d, 1 }));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.Redo();
        document.PositionTiles(5, 6, 1, 1);
        Assert.That(document.Events(7), Is.Empty);
    }

    [Test]
    public void DisabledOffsetDoesNotLeakIntoNewDrag()
    {
        var document = Chart();
        document.PasteEvents(2, [JObject.Parse("{eventType:'PositionTrack', positionOffset:[99,99], justThisTile:true, disabled:{positionOffset:true}}")], false);
        string before = State(document);
        document.PositionTiles(2, 2, 1, 2);
        JObject item = document.Events(2).Single();
        Assert.That(item["positionOffset"]!.Values<double>(), Is.EqualTo(new[] { 1d, 2 }));
        Assert.That(item["disabled"]!["positionOffset"]!.Value<bool>(), Is.False);
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
    }

    [Test]
    public void BackwardDirectionProtectsMidspinsAndExistingFullTurns()
    {
        var document = Chart(0);
        document.InsertTiles(0, [0, 0, 999, 90, 270, 90]);
        Assert.Multiple(() =>
        {
            Assert.That(document.IsTileBacktrack(0, 180), Is.True);
            Assert.That(document.IsTileBacktrack(1, 180), Is.True);
            Assert.That(document.IsTileBacktrack(1, 179), Is.False);
            Assert.That(document.IsTileBacktrack(2, 180), Is.False);
            Assert.That(document.IsTileBacktrack(3, 0), Is.True);
            Assert.That(document.IsTileBacktrack(4, 270), Is.False);
            Assert.That(document.IsTileBacktrack(6, 270), Is.True);
            Assert.That(document.FullSpinAngle(0), Is.Null);
            Assert.That(document.FullSpinAngle(3), Is.EqualTo(999));
        });
    }

    [Test]
    public void FullTurnTakesTwoBeatsAndPlainTailDeletionKeepsTheTrackPatch()
    {
        var document = Chart(0);
        document.InsertTiles(0, [0]);
        int version = document.PlaybackVersion;
        var before = document.SnapshotForPlayback();
        document.InsertTiles(1, [document.FullSpinAngle(1)!.Value]);
        var timing = FloorTimingCalculator.Calculate(document.SnapshotForPlayback());
        double beat = 60 / document.Settings.Value<double>("bpm");
        Assert.That(timing[2].EntryTime - timing[1].EntryTime, Is.EqualTo(2 * beat).Within(1e-6));
        Assert.That(document.IsTileBacktrack(2, 0), Is.True);
        document.DeleteTiles(2, 2);
        var patch = document.PlaybackPatchSince(version)!;
        Assert.That(patch.PreservesBindings, Is.True);
        patch.Apply(before.root);
        Assert.That(JToken.DeepEquals(before.root, document.SnapshotForPlayback().root), Is.True);
    }

    [Test]
    public void DragRangeActuallyMovesOnlySelectedPlayerFloorStates()
    {
        var document = Chart();
        document.PositionTiles(2, 4, 1, -2);
        Floor[] floors = Enumerable.Range(0, 7).Select(index =>
            new Floor(0, 180, new System.Numerics.Vector2(index * Floor.length * 2, 0)) { index = index, bpm = 120 }).ToArray();
        var states = FloorTrackStateResolver.Resolve(document.SnapshotForPlayback(), floors);
        for (int index = 0; index < states.Length; index++)
        {
            float factor = index is >= 2 and <= 4 ? Floor.length * 2 : 0;
            Assert.That(states[index].Transform.Offset.X, Is.EqualTo(factor).Within(1e-6), $"floor {index}");
            Assert.That(states[index].Transform.Offset.Y, Is.EqualTo(-factor * 2).Within(1e-6), $"floor {index}");
        }
    }

    [Test]
    public void DecorationAnchorsAndReferencesMoveAndUndoTogether()
    {
        var document = Chart();
        document.PasteDecorations([JObject.Parse("{eventType:'AddDecoration', floor:4, startTile:[4,'Start'], endTile:[-2,'End']}")]);
        JObject decoration = (JObject)document.Decorations.Last!;
        string before = State(document);
        document.InsertTiles(2, [0]);
        Assert.That(EditorDocument.Floor(decoration), Is.EqualTo(5));
        Assert.That(decoration["startTile"]![0]!.Value<int>(), Is.EqualTo(5));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
        document.DeleteTiles(3, 6);
        Assert.That(EditorDocument.Floor(decoration), Is.EqualTo(2));
        Assert.That(decoration["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        document.Undo();
        Assert.That(State(document), Is.EqualTo(before));
    }

    [Test]
    public void LongChartRepeatedInsertionKeepsReferencesAndUndoStable()
    {
        var document = Chart(10000);
        var item = Add(document, 10000, "[10000,'Start']", "[0,'End']");
        int version = document.ChangeVersion;
        for (int i = 0; i < 100; i++) document.InsertTiles(5000 + i, [45]);
        Assert.That(document.LastFloor, Is.EqualTo(10100));
        Assert.That(item["startTile"]![0]!.Value<int>(), Is.EqualTo(10100));
        Assert.That(document.ChangeVersion - version, Is.EqualTo(100));
        for (int i = 0; i < 100; i++) document.Undo();
        Assert.That(document.LastFloor, Is.EqualTo(10000));
        Assert.That(EditorDocument.Floor(item), Is.EqualTo(10000));
    }

    [TestCase(75, 120, 90)]
    [TestCase(100, 120, 120)]
    [TestCase(150, 120, 180)]
    public void PlaybackSnapshotCombinesRateWithoutChangingDocumentPitch(int percent, double pitch, double expected)
    {
        var document = Chart();
        document.Set(document.Settings, "pitch", new JValue(pitch));
        var snapshot = document.SnapshotForPlayback();
        snapshot.PutSetting("pitch", pitch * EditorCanvasInput.PlaybackMultiplier(percent, PlaybackRate.Configured));
        Assert.That(snapshot.root["settings"]!["pitch"]!.Value<double>(), Is.EqualTo(expected));
        Assert.That(document.Settings["pitch"]!.Value<double>(), Is.EqualTo(pitch));
    }
}
