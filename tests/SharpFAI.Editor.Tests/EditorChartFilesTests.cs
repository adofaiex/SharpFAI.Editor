using NUnit.Framework;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Overlays;
using SharpFAI.Editor.Storage;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Util;
using ChartJson = SharpFAI.Serialization.SimpleJSON;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class EditorChartFilesTests
{
    private DirectoryInfo _directory = null!;

    [SetUp]
    public void SetUp() => _directory = Directory.CreateTempSubdirectory("sharpfai-chart-files-");

    [TearDown]
    public void TearDown() => _directory.Delete(recursive: true);

    [TestCase(32766)]
    [TestCase(32768)]
    [TestCase(32773)]
    public void LoadingFromDiskPreservesTokensAcrossBufferBoundaries(int padding)
    {
        string path = Path.Combine(_directory.FullName, "buffer.adofai");
        string json = new string(' ', padding) +
            """
            {"angleData":[-180,90.125,1e2],"settings":{"song":"谱面\u2603\"歌"},"actions":[
                {"floor":2,"eventType":"Twirl"}],"custom":[null,true,false]}
            """;
        File.WriteAllText(path, json);
        Assert.That(JToken.DeepEquals(ChartJson.DeserializeToken(json), ChartJson.DeserializeTokenFile(path)), Is.True);
    }

    [Test]
    public void NormalDiskLoadsKeepSimpleTwirlsCompactAndPreserveAllAuthoredFields()
    {
        string path = Path.Combine(_directory.FullName, "compact-by-default.adofai");
        const string original = """
            {"angleData":[0,45,90,135],"settings":{"bpm":120},"actions":[
             {"floor":1,"eventType":"Twirl"},
             {"eventType":"Twirl","floor":2},
             {"floor":3,"eventType":"Twirl","active":false},
             {"floor":4,"eventType":"Twirl","custom":{"keep":[1,null,"谱面"]}}
            ],"decorations":[],"metadata":{"keep":true}}
            """;
        File.WriteAllText(path, original);
        var document = new EditorDocument(path);
        var snapshot = document.SnapshotForPlayback();
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.actions[0], Is.TypeOf<JRaw>());
            Assert.That(snapshot.actions[1], Is.TypeOf<JRaw>());
            Assert.That(snapshot.actions[2], Is.TypeOf<JObject>());
            Assert.That(snapshot.actions[3], Is.TypeOf<JObject>());
        });
        var twirl = document.Events(1).Single();
        document.Set(twirl, "active", false);
        document.Undo();
        document.Save(path);
        Assert.That(JToken.DeepEquals(JObject.Parse(original), JObject.Parse(File.ReadAllText(path))), Is.True);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OpenKeepsOneTwirlPerFloorAndPreservesOrderAndEnabledState(bool compact)
    {
        string path = Path.Combine(_directory.FullName, "duplicate-twirls.adofai");
        const string original = """
            {"angleData":[0,45,90],"settings":{"bpm":120},"decorations":[],"actions":[
             {"floor":0,"eventType":"Twirl"},
             {"floor":1,"eventType":"Twirl","active":false},
             {"floor":1,"eventType":"MoveCamera","tag":"a"},
             {"floor":2,"eventType":"Twirl","active":"Disabled","tag":"keep"},
             {"floor":1,"eventType":"Twirl","custom":{"keep":[1,null,"谱面"]}},
             {"floor":0,"eventType":"Twirl"},
             {"floor":3,"eventType":"Twirl","active":false},
             {"floor":1,"eventType":"Twirl"},
             {"floor":3,"eventType":"Twirl"},
             {"floor":1,"eventType":"MoveCamera","tag":"b"},
             {"floor":2,"eventType":"Twirl","active":false},
             {"floor":3,"eventType":"Twirl","tag":"later"}
            ]}
            """;
        File.WriteAllText(path, original);
        var document = new EditorDocument(path, compact);
        Assert.That(document.Modified || document.CanUndo, Is.False);
        Assert.That(File.ReadAllText(path), Is.EqualTo(original));
        Assert.That(document.ActionTokens.OfType<JRaw>().Count(), Is.EqualTo(compact ? 2 : 0));
        Assert.That(document.FloorAntennaEvents(0).Twirl, Is.EqualTo(1));
        Assert.That(document.FloorAntennaEvents(1).Twirl, Is.EqualTo(1));
        Assert.That(document.FloorAntennaEvents(2).Twirl, Is.Zero);
        Assert.That(document.FloorAntennaEvents(3).Twirl, Is.EqualTo(1));
        Assert.That(document.Events(2).Single()["tag"]!.Value<string>(), Is.EqualTo("keep"));
        Assert.That(document.Events(3).Single()["tag"], Is.Null);
        var source = (JArray)JObject.Parse(original)["actions"]!;
        var expected = new JArray(source[0], source[2], source[3], source[4], source[8], source[9]);
        document.Save(path);
        Assert.That(JToken.DeepEquals(JObject.Parse(File.ReadAllText(path))["actions"], expected), Is.True);
        Assert.That(new EditorDocument(path).ActionTokens.Count(), Is.EqualTo(expected.Count));
    }

    [Test]
    public void FromRootClonesOnceWithoutMaterializingCompactTokensOrSharingEditableData()
    {
        var root = new JObject
        {
            ["settings"] = new JObject { ["bpm"] = 120 },
            ["angleData"] = new JArray(0, 90),
            ["actions"] = new JArray(SharpFAI.Serialization.TwirlEventToken.Create(1)),
            ["decorations"] = new JArray(),
            ["metadata"] = new JObject { ["keep"] = new JArray(1, "value", null) },
        };
        var document = EditorDocument.FromRoot(null, root);
        Assert.That(document.SnapshotForPlayback().actions[0], Is.TypeOf<JRaw>());
        document.Set(document.Settings, "bpm", 240);
        document.Set(document.Events(1).Single(), "active", false);
        var snapshot = document.SnapshotForPlayback();
        snapshot.root["metadata"]!["keep"]![0] = 9;
        Assert.Multiple(() =>
        {
            Assert.That(root["settings"]!["bpm"]!.Value<int>(), Is.EqualTo(120));
            Assert.That(root["actions"]![0], Is.TypeOf<JRaw>());
            Assert.That(document.SnapshotForPlayback().root["metadata"]!["keep"]![0]!.Value<int>(), Is.EqualTo(1));
        });
    }

    [Test]
    public void FloorAntennaIncludesPackedTwirlsAndSkipsDisabledActions()
    {
        string path = Path.Combine(_directory.FullName, "antennas.adofai");
        File.WriteAllText(path, """
            {"angleData":[0,0,0],"settings":{"bpm":120},"actions":[
              {"floor":1,"eventType":"Twirl"},
              {"floor":1,"eventType":"SetSpeed","beatsPerMinute":240},
              {"floor":1,"eventType":"SetSpeed","beatsPerMinute":180,"angleOffset":90},
              {"floor":2,"eventType":"Twirl","active":false},
              {"floor":2,"eventType":"SetSpeed","active":"Disabled"}
            ],"decorations":[]}
            """);
        var chart = new EditorDocument(path, compactTwirls: true);
        Assert.That(chart.SnapshotForPlayback().actions[0], Is.TypeOf<JRaw>());
        Assert.That(chart.FloorAntennaEvents(1), Is.EqualTo((2, 1)));
        Assert.That(chart.FloorAntennaEvents(2), Is.EqualTo((0, 0)));
    }

    [Test]
    public void ChartAntennaFiltersTimingActionsAndRefreshesAfterChartEdits()
    {
        string path = Path.Combine(_directory.FullName, "chart-antennas.adofai");
        File.WriteAllText(path, """
            {"angleData":[0,0],"settings":{"bpm":120},"actions":[
              {"floor":1,"eventType":"Twirl"},
              {"floor":1,"eventType":"SetSpeed","beatsPerMinute":180},
              {"floor":1,"eventType":"Pause","duration":1.5},
              {"floor":1,"eventType":"Hold","duration":3},
              {"floor":1,"eventType":"Hold","duration":7,"active":"Disabled"},
              {"floor":1,"eventType":"ScalePlanets"},
              {"floor":1,"eventType":"PlanetRadius"},
              {"floor":1,"eventType":"ScaleRadius"},
              {"floor":1,"eventType":"Bookmark"},
              {"floor":1,"eventType":"CustomCue"},
              {"floor":1,"eventType":"AddDecoration"},
              {"floor":2,"eventType":"MoveCamera"}
            ],"decorations":[]}
            """);
        var chart = new EditorDocument(path, compactTwirls: true);
        var cache = new ChartAntennaEventCache();
        var all = new SharpFAI.ModApi.ChartAntennaFilter();
        cache.Bind(chart, all, "en-US");
        var summary = cache.Get(1);
        Assert.That((summary.Count, summary.SetSpeed, summary.Twirl), Is.EqualTo((4, 1, 1)));
        Assert.That(summary.OtherLabels, Does.Contain($"{EditorCatalog.Name("Pause")} {1.5:G}"));
        Assert.That(summary.OtherLabels, Does.Contain($"{EditorCatalog.Name("Hold")} 3"));
        Assert.That(summary.OtherLabels, Does.Not.Contain($"{EditorCatalog.Name("Hold")} 7"));
        Assert.That(chart.SnapshotForPlayback().actions[0], Is.TypeOf<JRaw>());

        var onlyPause = all with { EventTypes = new HashSet<string>(StringComparer.Ordinal) { "Pause" } };
        cache.Bind(chart, onlyPause, "en-US");
        Assert.That(cache.Get(1).Count, Is.EqualTo(1));
        Assert.That(cache.Get(2).Count, Is.Zero);
        chart.DeleteTiles(1, 1);
        cache.Bind(chart, onlyPause, "en-US");
        Assert.That(cache.Get(1).Count, Is.Zero);
        chart.Undo();
        cache.Bind(chart, onlyPause, "en-US");
        Assert.That(cache.Get(1).Count, Is.EqualTo(1));
    }

    [Test]
    public void CompactTwirlsCanBeSelectedAfterDeletingTilesAndStillUndoAndRedo()
    {
        string path = Path.Combine(_directory.FullName, "twirls.adofai");
        const string original = """
            {"angleData":[0,45,90,0,0],"settings":{"bpm":100},"actions":[
             {"floor":1,"eventType":"Twirl"},
             {"floor":3,"eventType":"Twirl"},
             {"floor":4,"eventType":"Twirl"},
             {"floor":5,"eventType":"Twirl","active":false}
            ],"decorations":[]}
            """;
        File.WriteAllText(path, original);
        var chart = new EditorDocument(path, compactTwirls: true);
        Assert.That(chart.SnapshotForPlayback().actions[0], Is.TypeOf<JRaw>());
        Assert.That(chart.IsReversedAt(5), Is.True);
        Assert.That(chart.CopyTiles(2, 4).Actions.Select(EditorDocument.Floor), Is.EqualTo(new[] { 1, 2 }));
        chart.DeleteTiles(1, 1);
        Assert.That(chart.Events(3).Single()["eventType"]!.Value<string>(), Is.EqualTo("Twirl"));
        chart.Undo();
        Assert.That(chart.Events(4).Single()["eventType"]!.Value<string>(), Is.EqualTo("Twirl"));
        Assert.That(chart.Events(1).Single()["eventType"]!.Value<string>(), Is.EqualTo("Twirl"));
        chart.Redo();
        Assert.That(chart.Events(1), Is.Empty);
        chart.Undo();
        Assert.That(chart.Events(1), Has.Count.EqualTo(1));
        chart.Save(path);
        Assert.That(JToken.DeepEquals(JObject.Parse(original), JObject.Parse(File.ReadAllText(path))), Is.True);
    }

    [Test]
    public void AMinuteCreatesARollingSnapshotWithoutSavingTheOriginalChart()
    {
        string source = Path.Combine(_directory.FullName, "谱面.adofai");
        var chart = new EditorDocument();
        chart.Save(source);
        string original = File.ReadAllText(source);
        var clock = new TestClock();
        var backup = new EditorAutoBackup(Path.Combine(_directory.FullName, "fallback"), clock);
        backup.Update(chart);
        chart.Set(chart.Settings, "song", "First edit");

        clock.Seconds = 59;
        backup.Update(chart);
        string copy = Path.Combine(_directory.FullName, "backup2.adofai");
        Assert.That(File.Exists(copy), Is.False);
        File.WriteAllText(copy, "Older backup from a previous run");

        clock.Seconds = 60;
        backup.Update(chart);
        chart.Set(chart.Settings, "song", "Second edit");
        backup.CompleteWrite(wait: true);
        Assert.That(new EditorDocument(copy).Settings.Value<string>("song"), Is.EqualTo("First edit"));

        clock.Seconds = 120;
        backup.Update(chart);
        backup.CompleteWrite(wait: true);
        Assert.That(_directory.GetFiles("*.adofai"), Has.Length.EqualTo(2));
        Assert.That(new EditorDocument(copy).Settings.Value<string>("song"), Is.EqualTo("Second edit"));
        Assert.That(File.ReadAllText(source), Is.EqualTo(original));
        Assert.That(chart.Path, Is.EqualTo(source));
        Assert.That(chart.Modified, Is.True);
    }

    [Test]
    public void BranchOnlyEditsRefreshAutomaticBackupsWithoutCommittingTheDraft()
    {
        string source = Path.Combine(_directory.FullName, "working.adofai");
        var root = BranchCompositionTests.MainChart();
        var main = EditorDocument.FromRoot(source, root);
        var track = BranchTrack.Create("draft", "Branch", 1, root);
        main.AddBranch(track);
        main.Save(source);
        string original = File.ReadAllText(source);
        int mainVersion = main.ChangeVersion;

        var branch = EditorDocument.CreateBranchDocument(source, track.Source);
        var active = new EditorDocument.BranchDraft(track.Id, branch);
        var clock = new TestClock();
        var backup = new EditorAutoBackup(_directory.FullName, clock);
        backup.Update(main);

        branch.InsertTiles(0, [0]);
        clock.Seconds = 60;
        backup.Update(main, active);
        backup.CompleteWrite(wait: true);
        string copy = Path.Combine(_directory.FullName, EditorAutoBackup.FileName);
        Assert.That(new EditorDocument(copy).FindBranch(track.Id)!.FloorCount, Is.EqualTo(2));

        branch.InsertTiles(1, [90]);
        clock.Seconds = 120;
        backup.Update(main, active);
        backup.CompleteWrite(wait: true);
        Assert.Multiple(() =>
        {
            Assert.That(new EditorDocument(copy).FindBranch(track.Id)!.FloorCount, Is.EqualTo(3));
            Assert.That(main.FindBranch(track.Id)!.FloorCount, Is.EqualTo(1));
            Assert.That(main.ChangeVersion, Is.EqualTo(mainVersion));
            Assert.That(main.Modified, Is.False);
            Assert.That(branch.Modified, Is.True);
            Assert.That(File.ReadAllText(source), Is.EqualTo(original));
        });
    }

    [Test]
    public void UntitledChartsAreBackedUpInApplicationStorageOnlyAfterEditing()
    {
        var chart = new EditorDocument();
        var clock = new TestClock();
        string destination = Path.Combine(_directory.FullName, "Backups");
        var backup = new EditorAutoBackup(destination, clock);
        backup.Update(chart);
        clock.Seconds = 60;
        backup.Update(chart);
        backup.CompleteWrite(wait: true);
        Assert.That(Directory.Exists(destination), Is.False);

        chart.Set(chart.Settings, "song", "An unsaved chart");
        clock.Seconds = 120;
        backup.Update(chart);
        backup.CompleteWrite(wait: true);
        var reopened = new EditorDocument(Path.Combine(destination, "backup2.adofai"));
        Assert.That(reopened.Settings.Value<string>("song"), Is.EqualTo("An unsaved chart"));
        Assert.That(chart.Path, Is.Null);
        Assert.That(chart.Modified, Is.True);
    }

    [Test]
    public void SavedAndRestoredValuesDoNotProduceBackups()
    {
        string source = Path.Combine(_directory.FullName, "saved.adofai");
        var chart = new EditorDocument();
        chart.Save(source);
        var clock = new TestClock();
        var backup = new EditorAutoBackup(Path.Combine(_directory.FullName, "fallback"), clock);
        backup.Update(chart);
        clock.Seconds = 60;
        backup.Update(chart);
        var original = chart.Settings["song"]?.DeepClone();
        chart.Set(chart.Settings, "song", "Temporary");
        chart.Set(chart.Settings, "song", original);
        clock.Seconds = 120;
        backup.Update(chart);
        backup.CompleteWrite(wait: true);
        Assert.That(File.Exists(Path.Combine(_directory.FullName, "backup2.adofai")), Is.False);
    }

    [Test]
    public void SaveAsCopiesReferencedMusicAndDecorationImages()
    {
        string source = _directory.CreateSubdirectory("original").FullName;
        string destination = _directory.CreateSubdirectory("copied").FullName;
        var chart = new EditorDocument();
        chart.Set(chart.Settings, "songFilename", "audio/song.mp3");
        chart.Add(JObject.Parse("""{"floor":0,"eventType":"AddDecoration","decorationImage":"images/装飾.png"}"""), true);
        chart.Save(Path.Combine(source, "level.adofai"));
        Directory.CreateDirectory(Path.Combine(source, "audio"));
        File.WriteAllText(Path.Combine(source, "audio", "song.ogg"), "music fixture");
        Directory.CreateDirectory(Path.Combine(source, "images"));
        File.WriteAllText(Path.Combine(source, "images", "装飾.png"), "image fixture");

        string result = Path.Combine(destination, "level.adofai");
        chart.Save(result);
        Assert.Multiple(() =>
        {
            Assert.That(LevelAudioLocator.Find(chart.SnapshotForPlayback(), result), Is.EqualTo(Path.Combine(destination, "audio", "song.ogg")));
            Assert.That(File.ReadAllText(Path.Combine(destination, "images", "装飾.png")), Is.EqualTo("image fixture"));
            Assert.That(new EditorDocument(result).Decorations[0]!.Value<string>("decorationImage"), Is.EqualTo("images/装飾.png"));
        });
    }

    [Test]
    public void AutomaticBackupContainsAllJsonChunks()
    {
        string source = Path.Combine(_directory.FullName, "large.adofai");
        var chart = new EditorDocument();
        for (int i = 0; i < 600; i++)
            chart.Add(new JObject { ["floor"] = 0, ["eventType"] = "EditorComment", ["comment"] = new string('文', 128) }, false);
        chart.Save(source);

        var clock = new TestClock();
        var backup = new EditorAutoBackup(_directory.FullName, clock);
        backup.Update(chart);
        chart.Set(chart.Settings, "song", "Snapshot after save");
        clock.Seconds = 60;
        backup.Update(chart);
        backup.CompleteWrite(wait: true);
        var reopened = new EditorDocument(Path.Combine(_directory.FullName, "backup2.adofai"));
        Assert.That(JToken.DeepEquals(reopened.SnapshotForPlayback().root, chart.SnapshotForPlayback().root), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EditingTheBackupItselfPreservesTheOriginalFile(bool inFallbackDirectory)
    {
        string fallback = _directory.CreateSubdirectory("Backups").FullName;
        string source = Path.Combine(inFallbackDirectory ? fallback : _directory.FullName, "backup2.adofai");
        var chart = new EditorDocument();
        chart.Save(source);
        string original = File.ReadAllText(source);
        var clock = new TestClock();
        var backup = new EditorAutoBackup(fallback, clock);
        backup.Update(chart);
        chart.Set(chart.Settings, "song", "Recovered edits");
        clock.Seconds = 60;
        backup.Update(chart);
        backup.CompleteWrite(wait: true);

        string result = Path.Combine(inFallbackDirectory ? Path.Combine(fallback, "Recovery") : fallback, "backup2.adofai");
        Assert.That(new EditorDocument(result).Settings.Value<string>("song"), Is.EqualTo("Recovered edits"));
        Assert.That(File.ReadAllText(source), Is.EqualTo(original));
    }

    [TestCase("MoveCamera,MoveCamera", "MoveCamera")]
    [TestCase("MoveCamera,Flash", "")]
    [TestCase("!Flash,MoveCamera", "MoveCamera")]
    [TestCase("!MoveCamera", null)]
    [TestCase("Flash,Checkpoint", "Checkpoint")]
    [TestCase("MoveCamera,SetFloorIcon", null)]
    public void TileEventIconsUseTheCommonTypeForActiveEvents(string types, string? expected)
    {
        var chart = new EditorDocument();
        foreach (string type in types.Split(','))
            chart.Add(new JObject { ["floor"] = 0, ["eventType"] = type.TrimStart('!'), ["active"] = !type.StartsWith('!') },
                decoration: false);
        Assert.That(chart.FloorEventIcon(0), Is.EqualTo(expected));
    }

    [Test]
    public void MidspinCannotStartTheChartAndDeletingAllTilesCanBeUndone()
    {
        var chart = new EditorDocument();
        int initial = chart.LastFloor;
        chart.InsertTiles(0, [999]);
        Assert.That(chart.LastFloor, Is.EqualTo(initial));
        Assert.That(chart.CanUndo, Is.False);
        chart.DeleteTiles(1, initial);
        Assert.That(chart.LastFloor, Is.Zero);
        chart.Undo();
        Assert.That(chart.LastFloor, Is.EqualTo(initial));
    }

    [Test]
    public void PendingInsertAndAppendCanRebuildPlaybackWithoutSnapshottingTheEditor()
    {
        var chart = new EditorDocument();
        var later = JObject.Parse("""{"floor":4,"eventType":"MoveTrack","startTile":[4,"Start"],"endTile":[-1,"End"]}""");
        chart.Add(later, decoration: false);
        int version = chart.PlaybackVersion;
        var playback = chart.SnapshotForPlayback();
        chart.ForgetEffectChangesThrough(version);

        chart.InsertTiles(2, [90]);
        var added = JObject.Parse("""{"floor":3,"eventType":"Twirl"}""");
        chart.Add(added, decoration: false);
        chart.PlaybackPatchSince(version)!.Apply(playback.root);
        Assert.That(JToken.DeepEquals(playback.root, chart.SnapshotForPlayback().root), Is.True);
        Assert.That(chart.Events(5), Is.EqualTo(new[] { later }));
        Assert.That(chart.Events(3), Is.EqualTo(new[] { added }));
        chart.Undo();
        chart.Undo();
        Assert.That(chart.Events(4), Is.EqualTo(new[] { later }));
        Assert.That(chart.Events(5), Is.Empty);
        Assert.That(chart.PlaybackPatchSince(version), Is.Null);
    }

    [Test]
    public void LargeChartTailAppendPreservesEarlierBindingsAndUndo()
    {
        var chart = new EditorDocument();
        chart.InsertTiles(0, new double[20_000]);
        int oldLast = chart.LastFloor;
        var first = JObject.Parse("""{"floor":1,"eventType":"MoveTrack","startTile":[1,"Start"],"endTile":[2,"Start"]}""");
        var tail = JObject.Parse("""{"floor":3,"eventType":"Twirl"}""");
        tail["floor"] = oldLast;
        chart.Add(first, false);
        chart.Add(tail, false);
        var original = chart.SnapshotForPlayback();
        int version = chart.PlaybackVersion;
        chart.ForgetEffectChangesThrough(version);

        chart.InsertTiles(oldLast, [90]);
        var patch = chart.PlaybackPatchSince(version)!;
        Assert.That(patch.PreservesBindings, Is.True);
        patch.Apply(original.root);
        Assert.That(JToken.DeepEquals(original.root, chart.SnapshotForPlayback().root), Is.True);
        Assert.That(chart.Events(oldLast).Single(), Is.SameAs(tail));
        Assert.That(chart.DecorationListVersion, Is.Zero);
        chart.Undo();
        Assert.That(chart.LastFloor, Is.EqualTo(oldLast));
        chart.Redo();
        chart.InsertTiles(oldLast - 1, [180]);
        Assert.That(chart.Events(oldLast + 1).Single(), Is.SameAs(tail));
        chart.Undo();
        Assert.That(chart.Events(oldLast).Single(), Is.SameAs(tail));
    }

    [Test]
    public void MixedAppendedActionsAndDecorationsPreserveEventOrderAndExistingModels()
    {
        var chart = new EditorDocument();
        chart.Add(JObject.Parse("""{"floor":0,"eventType":"MoveDecorations","tag":"old","opacity":80}"""), false);
        chart.Add(JObject.Parse("""{"floor":0,"eventType":"AddText","decText":"old"}"""), true);
        var original = chart.SnapshotForPlayback();
        var previous = PlaybackEventBinder.BindForEditor(original);
        int version = chart.PlaybackVersion;
        chart.ForgetEffectChangesThrough(version);
        int last = chart.LastFloor;
        chart.Add(new JObject { ["floor"] = last, ["eventType"] = "AddText", ["decText"] = "new" }, true);
        chart.Add(new JObject { ["floor"] = last, ["eventType"] = "MoveCamera", ["duration"] = 2 }, false);
        var patch = chart.PlaybackPatchSince(version)!;
        var updated = PlaybackEventBinder.AppendEditorEvents(previous, patch.AppendedEvents!, chart.Settings);
        var full = PlaybackEventBinder.BindForEditor(chart.SnapshotForPlayback());
        Assert.That(updated.Select(item => (item.EventType, item.Floor, item.SourceIndex)),
            Is.EqualTo(full.Select(item => (item.EventType, item.Floor, item.SourceIndex))));
        Assert.That(updated[0], Is.SameAs(previous[0]));
        Assert.That(updated[2], Is.SameAs(previous[1]));
    }

    [Test]
    public void ConsecutiveTileInsertionsPreserveAnchorsAndMatchAFullPlaybackRebuild()
    {
        var chart = new EditorDocument();
        chart.InsertTiles(0, [0, 90, 90, 0, 315, 0]);
        var motion = JObject.Parse("""{"floor":5,"eventType":"MoveTrack","startTile":[4,"Start"],"endTile":[-1,"End"]}""");
        var decoration = JObject.Parse("""{"floor":4,"eventType":"AddDecoration","decorationImage":"test.png"}""");
        chart.Add(motion, decoration: false);
        chart.Add(decoration, decoration: true);
        chart.Add(JObject.Parse("""{"floor":4,"eventType":"SetSpeed","speedType":"Bpm","beatsPerMinute":210}"""), false);
        chart.Add(JObject.Parse("""{"floor":5,"eventType":"Twirl"}"""), false);
        chart.Add(JObject.Parse("""{"floor":3,"eventType":"Pause","active":false,"duration":2}"""), false);
        chart.Add(JObject.Parse("""{"floor":5,"eventType":"PlanetRadius","scale":80}"""), false);
        chart.Add(JObject.Parse("""{"floor":4,"eventType":"MoveDecorations","tag":"test","rotation":10}"""), false);
        chart.Add(JObject.Parse("""{"floor":5,"eventType":"PositionTrack","relativeTo":[4,"Start"],"positionOffset":[0,0]}"""), false);
        int version = chart.PlaybackVersion;
        var original = chart.SnapshotForPlayback();
        var oldEvents = PlaybackEventBinder.BindForEditor(original);
        chart.ForgetEffectChangesThrough(version);

        chart.InsertTiles(2, [45]);
        chart.InsertTiles(3, [90, 135]);
        chart.InsertTiles(5, [0]);
        Assert.That(chart.HasOnlyTileEditsSince(version), Is.True);
        var patched = original.CreateSnapshot(chart.PlaybackPath);
        chart.PlaybackPatchSince(version)!.Apply(patched.root);
        patched = patched.CreateSnapshot(chart.PlaybackPath);
        Assert.That(JToken.DeepEquals(patched.root, chart.SnapshotForPlayback().root), Is.True);
        Assert.That(chart.Events(9), Does.Contain(motion));
        Assert.That(EditorDocument.Floor(decoration), Is.EqualTo(8));

        var full = PlaybackEventBinder.ForPlayback(patched);
        var coreEvents = FloorCoreEvents.Read(patched);
        var fullyBound = PlaybackEventBinder.BindForEditor(patched);
        var relocated = PlaybackEventBinder.RelocateEditorEvents(original, patched, oldEvents, CancellationToken.None);
        Assert.That(relocated.Select(e => (e.EventType, e.Floor, e.SourceIndex)),
            Is.EqualTo(fullyBound.Select(e => (e.EventType, e.Floor, e.SourceIndex))));
        Assert.That(JToken.DeepEquals(JArray.FromObject(relocated), JArray.FromObject(fullyBound)), Is.True);
        Assert.That(JToken.DeepEquals(JArray.FromObject(PlaybackEventBinder.BindForPlayback(full)), JArray.FromObject(fullyBound)), Is.True);
        var position = relocated.OfType<PositionTrack>().Single();
        Assert.That(position.RelativeTo!.Value.Resolve(position.Floor, chart.LastFloor), Is.EqualTo(8));
        var fullFloors = full.CreateFloors(default, false, false);
        var reducedFloors = patched.CreatePlaybackFloors(coreEvents);
        Assert.That(reducedFloors.Select(f => (f.index, f.angle, f.bpm, f.icon, f.isCW)),
            Is.EqualTo(fullFloors.Select(f => (f.index, f.angle, f.bpm, f.icon, f.isCW))));
        Assert.That(LevelRenderer.BuildTimeline(patched, reducedFloors, relocated, coreEvents).EntryTimes,
            Is.EqualTo(LevelRenderer.BuildTimeline(full, fullFloors, fullyBound).EntryTimes));

        chart.Undo();
        chart.Undo();
        chart.Undo();
        Assert.That(chart.Events(5), Does.Contain(motion));
        Assert.That(JToken.DeepEquals(chart.SnapshotForPlayback().root, original.root), Is.True);
        chart.Redo();
        chart.Redo();
        chart.Redo();
        Assert.That(JToken.DeepEquals(chart.SnapshotForPlayback().root, patched.root), Is.True);
    }

    [Test]
    public void LastOpenedChartPersistsAcrossSessionsAndCanBeReopened()
    {
        string record = Path.Combine(_directory.FullName, "prefs", "last-chart.txt");
        string chart = Path.Combine(_directory.FullName, "上次的谱面 🌀.adofai");
        var history = new LastOpenedChart(record);
        Assert.That(history.Read(), Is.Null);
        new EditorDocument().Save(chart);

        history.Remember(Path.Combine(_directory.FullName, "previous.adofai"));
        history.Remember(chart);
        string? remembered = new LastOpenedChart(record).Read();
        Assert.That(remembered, Is.EqualTo(chart));
        Assert.That(new EditorDocument(remembered).Path, Is.EqualTo(chart));
    }

    private sealed class TestClock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }
}
