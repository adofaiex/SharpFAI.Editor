using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Storage;
using SharpFAI.Editor.Widgets;

namespace SharpFAI.Editor.Tests;

public sealed class TrackFavoritesTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp() => _directory = Directory.CreateTempSubdirectory("sharpfai-favorites-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_directory, true);

    private static EditorDocument Source()
    {
        var document = new EditorDocument();
        document.InsertTiles(0, [0, 45, 999, 90, 0]);
        document.PasteEvents(2, [JObject.Parse("{eventType:'MoveTrack',startTile:[3,'Start'],endTile:[4,'Start'],tag:'2025-08-03T00:00:00Z'}")], false);
        document.PasteEvents(3, [JObject.Parse("{eventType:'Twirl'}")], false);
        document.PasteEvents(4, [JObject.Parse("{eventType:'AddDecoration',relativeTo:'Tile'}"),
            JObject.Parse("{eventType:'AddDecoration',relativeTo:'Global'}")], true);
        return document;
    }

    [Test]
    public void FavoritePreviewPreservesCornersAndEverySelectedTile()
    {
        var path = new TrackPreviewPath([0, 90, 180]);
        Assert.That(path.Count, Is.EqualTo(3));
        Assert.That(path.Tile(0).exitAngle, Is.EqualTo(-180));
        Assert.That(path.Tile(0).entryAngle, Is.EqualTo(90));
        Assert.That(path.Tile(1).entryAngle, Is.EqualTo(180));
        Assert.That(path.Tile(2).entryAngle, Is.EqualTo(180));
        Assert.That(path.Center(2).X, Is.EqualTo(0).Within(.001));
        Assert.That(path.Center(2).Y, Is.EqualTo(150).Within(.001));
    }

    [Test]
    public void ModPreviewJoinsAnchorAndFollowingTileAndResolvesMidspin()
    {
        var path = new TrackPreviewPath([999, 0, 90], incoming: 90, spacing: 100, includeAnchor: true, following: 45);
        Assert.That(path.Count, Is.EqualTo(4));
        Assert.That(path.Tile(0).isMidspin, Is.True);
        Assert.That(path.Tile(0).entryAngle, Is.EqualTo(270));
        Assert.That(path.Tile(1).isMidspin, Is.False);
        Assert.That(path.Center(1).Y, Is.EqualTo(-100).Within(.001));
        Assert.That(path.Center(3).X, Is.EqualTo(100).Within(.001));
        Assert.That(path.Center(3).Y, Is.EqualTo(0).Within(.001));
        Assert.That(path.Tile(3).entryAngle, Is.EqualTo(45));
    }

    [Test]
    public void SavedTrackPastesAcrossChartsWithLocalReferencesAndUndo()
    {
        var source = Source();
        var store = new TrackFavorites(_directory);
        store.Save(new("  测试 / 轨道  ", source.CopyTiles(2, 4)));
        source.DeleteTiles(2, 4);
        var reopened = new TrackFavorites(_directory);
        Assert.That(reopened.Load(), Is.Zero);
        var favorite = reopened.Items.Single();
        Assert.That(favorite.Name, Is.EqualTo("测试 / 轨道"));
        Assert.That(favorite.IncludeEvents, Is.True);
        Assert.That(favorite.Track.Angles, Is.EqualTo(new double[] { 45, 999, 90 }));
        var target = new EditorDocument();
        target.InsertTiles(0, [0, 0]);
        var before = target.SnapshotForPlayback().root.ToString();
        Assert.That(target.PasteTiles(1, 1, favorite.Track, true), Is.EqualTo(4));
        Assert.That(target.Events(2).Single()["tag"]!.Type, Is.EqualTo(JTokenType.String));
        Assert.That(EditorDocument.Type(target.Events(3).Single()), Is.EqualTo("Twirl"));
        Assert.That(EditorDocument.Floor(target.Decorations.OfType<JObject>().Single()), Is.EqualTo(4));
        Assert.That(target.PasteTiles(4, 4, favorite.Track, true), Is.EqualTo(7));
        Assert.That(target.Events(5).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(6));
        target.Undo();
        target.Undo();
        Assert.That(target.SnapshotForPlayback().root.ToString(), Is.EqualTo(before));
    }

    [Test]
    public void FavoriteKeepsOnlySelectedModEventsAndPastesIndependentCopies()
    {
        var source = Source();
        source.AddModEvent("test/outside", new("Outside", 1, []), 1);
        source.AddModEvent("test/flash", new("Flash", 1, []), 4);
        var original = source.ModEvents![1]!;
        original["payload"]!["intensity"] = 25;
        var store = new TrackFavorites(_directory);
        store.Save(new("带事件", source.CopyFavoriteTiles(2, 4)));
        Assert.That(store.Load(), Is.Zero);
        var favorite = store.Items.Single();
        var track = favorite.Track;
        Assert.That(track.EventCount, Is.EqualTo(3));
        Assert.That(track.ModEvents.Single()["anchor"]!["floor"]!.Value<int>(), Is.EqualTo(2));
        Assert.That(original["anchor"]!["floor"]!.Value<int>(), Is.EqualTo(4));
        EditorDocument.OpenFavorite(track).ModEvents![0]!["payload"]!["intensity"] = 0;

        var target = new EditorDocument();
        var before = target.SnapshotForPlayback().root;
        Assert.That(target.PasteTiles(1, 1, track, true), Is.EqualTo(4));
        var first = target.SnapshotForPlayback().root;
        Assert.That(target.PasteTiles(1, 1, track, true), Is.EqualTo(4));
        var events = target.ModEvents!.OfType<JObject>().ToArray();
        Assert.That(events.Select(item => item["anchor"]!["floor"]!.Value<int>()), Is.EqualTo(new[] { 7, 4 }));
        Assert.That(events.Select(item => item["id"]!.ToString()).Append(original["id"]!.ToString()), Is.Unique);
        Assert.That(events.All(item => item["payload"]!["intensity"]!.Value<int>() == 25), Is.True);
        var second = target.SnapshotForPlayback().root;
        target.Undo();
        Assert.That(JToken.DeepEquals(target.SnapshotForPlayback().root, first), Is.True);
        target.Undo();
        Assert.That(JToken.DeepEquals(target.SnapshotForPlayback().root, before), Is.True);
        target.Redo();
        target.Redo();
        Assert.That(JToken.DeepEquals(target.SnapshotForPlayback().root, second), Is.True);

        var branch = EditorDocument.FromRoot(Path.Combine(_directory, "branch.adofai"), before, true);
        Assert.That(branch.PasteTiles(1, 1, track, true), Is.EqualTo(4));
        Assert.That(branch.ModEvents, Is.Null);
        Assert.That(branch.Decorations, Is.Empty);
        Assert.That(EditorDocument.Type(branch.Events(3).Single()), Is.EqualTo("Twirl"));
    }

    [Test]
    public void EventChoicePersistsAndLegacyFavoritesIncludeEvents()
    {
        var source = Source();
        var store = new TrackFavorites(_directory);
        source.AddModEvent("test/flash", new("Flash", 1, []), 2);
        var withoutEvents = new TrackFavorite("砖块", source.CopyFavoriteTiles(2, 4))
        {
            IncludeEvents = false
        };
        store.Save(withoutEvents);
        Assert.That(withoutEvents.Track.Actions, Has.Length.EqualTo(2));
        Assert.That(store.Items.Single().Track.Actions, Is.Empty);
        store.Save(store.Items.Single() with { Name = "改名" });
        store.Load();
        var saved = store.Items.Single();
        Assert.That(saved.IncludeEvents, Is.False);
        Assert.That(saved.Track.Actions, Is.Empty);
        Assert.That(saved.Track.ModEvents, Is.Empty);
        Assert.That(saved.Track.Decorations.Length, Is.EqualTo(1));
        var target = new EditorDocument();
        Assert.That(target.PasteTiles(1, 1, saved.Track, true), Is.EqualTo(4));
        Assert.That(target.ActionTokens, Is.Empty);
        Assert.That(target.Decorations, Has.Count.EqualTo(1));
        target.Undo();
        Assert.That(target.Decorations, Is.Empty);

        string legacyFile = Path.Combine(_directory, $"{Guid.NewGuid():N}.json");
        var oldTrack = JObject.FromObject(source.CopyTiles(2, 4));
        oldTrack.Remove("ModEvents");
        File.WriteAllText(legacyFile,
            new JObject
            {
                ["Name"] = "旧收藏",
                ["Track"] = oldTrack
            }.ToString());
        Assert.That(store.Load(), Is.Zero);
        var legacy = store.Items.Single(item => item.Name == "旧收藏");
        Assert.That(legacy.IncludeEvents, Is.True);
        Assert.That(legacy.Track.Actions.Length, Is.EqualTo(2));
    }

    [Test]
    public void PreviewShowsActiveEventsAndDecorationsAtRelativeTiles()
    {
        var source = Source();
        source.AddModEvent("test/flash", new("Flash", 1, []), 2);
        source.PasteEvents(4, [JObject.Parse("{eventType:'Pause',active:false}")], false);
        var track = source.CopyFavoriteTiles(2, 4);
        var icons = TrackThumbnail.Markers(track, true).ToDictionary(marker => marker.Floor, marker => marker.Types);
        Assert.That(icons[0], Is.EqualTo(new[] { "MoveTrack", "test/flash" }));
        Assert.That(icons[1], Is.EqualTo(new[] { "Twirl" }));
        Assert.That(icons[2], Is.EqualTo(new[] { "AddDecoration" }));
        Assert.That(TrackThumbnail.Markers(track, false).Single().Types, Is.EqualTo(new[] { "AddDecoration" }));
    }

    [Test]
    public void FullEditorRemapsAnchorsAndReferencesThroughInsertionUndoAndPaste()
    {
        var source = Source();
        source.AddModEvent("test/flash", new("Flash", 1, []), 4);
        var track = source.CopyFavoriteTiles(2, 4);
        track.Actions[0]["endTile"] = new JArray(4 - track.SourceLastFloor, "End");
        var editor = EditorDocument.OpenFavorite(track);
        Assert.That(editor.Modified || editor.CanUndo, Is.False);
        Assert.That(editor.LastFloor, Is.EqualTo(3));
        Assert.That(editor.Events(1).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(2));
        Assert.That(editor.Events(1).Single()["endTile"]![0]!.Value<int>(), Is.Zero);
        Assert.That(editor.ModEvents![0]!["anchor"]!["floor"]!.Value<int>(), Is.EqualTo(3));
        editor.InsertTiles(1, [90]);
        editor.Undo();
        Assert.That(JToken.DeepEquals(JObject.FromObject(editor.EditedFavorite(track)), JObject.FromObject(track)), Is.True);
        editor.Redo();
        editor.PasteEvents(2, [JObject.Parse("{eventType:'Bookmark'}")], false);
        var saved = editor.EditedFavorite(track);
        Assert.That(saved.Angles, Is.EqualTo(new double[] { 45, 90, 999, 90 }));
        var target = new EditorDocument();
        Assert.That(target.PasteTiles(3, 3, saved, true), Is.EqualTo(7));
        Assert.That(target.Events(4).Single()["startTile"]![0]!.Value<int>(), Is.EqualTo(6));
        Assert.That(target.Events(4).Single()["endTile"]![0]!.Value<int>() + target.LastFloor, Is.EqualTo(7));
        Assert.That(EditorDocument.Type(target.Events(5).Single()), Is.EqualTo("Bookmark"));
        Assert.That(target.ModEvents![0]!["anchor"]!["floor"]!.Value<int>(), Is.EqualTo(7));
        Assert.That(target.Decorations.Single()["floor"]!.Value<int>(), Is.EqualTo(7));
    }

    [Test]
    public void FavoriteEditorRejectsUnsavedPivotEventsAndTooShortTracks()
    {
        var track = Source().CopyFavoriteTiles(2, 4);
        var editor = EditorDocument.OpenFavorite(track);
        editor.AddModEvent("test/flash", new("Flash", 1, []), 0);
        Assert.Throws<InvalidDataException>(() => editor.EditedFavorite(track));
        editor.Undo();
        editor.DeleteTiles(2, 3);
        Assert.Throws<InvalidDataException>(() => editor.EditedFavorite(track));
    }

    [Test]
    public void EditDraftIsolatesEventsAndDecorations()
    {
        var favorite = new TrackFavorite("原版", Source().CopyTiles(2, 4));
        var draft = EditorDocument.OpenFavorite(favorite.Track);
        draft.Events(1).Single()["tag"] = "changed";
        draft.Decorations[0]!["color"] = "red";
        Assert.That(favorite.Track.Actions[0]["tag"]!.ToString(), Is.Not.EqualTo("changed"));
        Assert.That(favorite.Track.Decorations[0]["color"], Is.Null);
    }

    [Test]
    public void EditDraftIsIsolatedAndRenameReplaceAndDeletePersist()
    {
        var source = Source();
        var store = new TrackFavorites(_directory);
        var favorite = new TrackFavorite("名字", source.CopyTiles(1, 2));
        store.Save(favorite);
        var draft = EditorDocument.OpenFavorite(favorite.Track);
        draft.DeleteTiles(1, 1);
        draft.InsertTiles(0, [135]);
        Assert.That(store.Items.Single().Track.Angles[0], Is.Zero);
        store.Save(favorite with { Name = "转弯", Track = draft.EditedFavorite(favorite.Track) });
        store.Load();
        Assert.That(store.Items.Single().Track.Angles[0], Is.EqualTo(135));
        Assert.That(store.Items.Single().Name, Is.EqualTo("转弯"));
        store.Save(store.Items.Single() with { Track = source.CopyTiles(2, 4) });
        store.Load();
        Assert.That(store.Items.Single().Id, Is.EqualTo(favorite.Id));
        Assert.That(store.Items.Single().Track.Angles.Length, Is.EqualTo(3));
        store.Delete(store.Items.Single());
        store.Load();
        Assert.That(store.Items, Is.Empty);
    }

    [Test]
    public void BadFileDoesNotHideOtherFavoritesOrAllowInvalidUpdates()
    {
        var source = Source();
        var store = new TrackFavorites(_directory);
        var favorite = new TrackFavorite("valid", source.CopyTiles(1, 2));
        store.Save(favorite);
        File.WriteAllText(Path.Combine(_directory, $"{Guid.NewGuid():N}.json"), "{");
        Assert.That(store.Load(), Is.EqualTo(1));
        Assert.Throws<InvalidDataException>(() => store.Save(favorite with { Name = "   " }));
        Assert.Throws<InvalidDataException>(() => store.Save(favorite with { Track = source.CopyTiles(1, 1) }));
        store.Load();
        Assert.That(store.Items.Single().Name, Is.EqualTo("valid"));
    }
}
