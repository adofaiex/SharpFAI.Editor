using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.ModApi;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Mods;
using SharpFAI.Player.Engine;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class BranchTrackPersistenceTests
{
    private DirectoryInfo _directory = null!;

    [SetUp]
    public void SetUp() => _directory = Directory.CreateTempSubdirectory("sharpfai-branches-");

    [TearDown]
    public void TearDown() => _directory.Delete(recursive: true);

    [Test]
    public void MergedSaveCanBeReopenedAndEditedAsSourceBranches()
    {
        string path = Path.Combine(_directory.FullName, "level.adofai");
        var document = EditorDocument.FromRoot(path, BranchCompositionTests.MainChart());
        document.EnableBranchAuthoring();
        BranchTrack branch = BranchTrack.Create("branch-a", "分轨 1", 1,
            (JObject)document.SnapshotForPlayback().root);
        branch = branch with
        {
            Source = new JObject
            {
                ["settings"] = new JObject
                {
                    ["bpm"] = 240,
                    ["offset"] = 0,
                    ["countdownTicks"] = 0,
                    ["separateCountdownTime"] = false,
                    ["version"] = 19,
                },
                ["angleData"] = new JArray(0, 0),
                ["actions"] = new JArray(),
                ["decorations"] = new JArray(),
            },
        };
        document.AddBranch(branch);

        document.Save(path);
        JObject baked = JObject.Parse(File.ReadAllText(path));
        Assert.That(baked["angleData"]!.Values<double>(), Does.Contain(999));
        Assert.That(baked[BranchWorkspaceData.RootKey], Is.TypeOf<JObject>());

        var reopened = new EditorDocument(path);
        Assert.Multiple(() =>
        {
            Assert.That(reopened.HasBranchAuthoring, Is.True);
            Assert.That(reopened.Branches, Has.Count.EqualTo(1));
            Assert.That(reopened.LastFloor, Is.EqualTo(4), "The editor should expose the original main source.");
            Assert.That(reopened.Branches[0].Source["angleData"]!.Values<double>(), Is.EqualTo(new[] { 0d, 0d }));
        });

        reopened.CommitBranchSource("branch-a", new JObject
        {
            ["settings"] = reopened.Branches[0].Source["settings"]!.DeepClone(),
            ["angleData"] = new JArray(270, 0, 90),
            ["actions"] = new JArray(),
            ["decorations"] = new JArray(),
        });
        reopened.Save(path);

        var reopenedAgain = new EditorDocument(path);
        Assert.That(reopenedAgain.Branches[0].Source["angleData"]!.Values<double>(),
            Is.EqualTo(new[] { 270d, 0d, 90d }));
        Assert.That(reopenedAgain.Branches[0].Revision, Is.EqualTo(2));
    }

    [Test]
    public void InsertingAndDeletingMainFloorsRemapsBranchAnchorsAndUndoRestoresThem()
    {
        var document = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        document.EnableBranchAuthoring();
        document.AddBranch(BranchTrack.Create("branch-a", "分轨 1", 2,
            (JObject)document.SnapshotForPlayback().root));

        document.InsertTiles(1, [45]);
        Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(3));
        document.Undo();
        Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(2));
        document.Redo();
        Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(3));

        document.DeleteTiles(2, 3);
        Assert.Multiple(() =>
        {
            Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(1));
            Assert.That(document.FindBranch("branch-a")!.AnchorValid, Is.False);
        });
        document.Undo();
        Assert.Multiple(() =>
        {
            Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(3));
            Assert.That(document.FindBranch("branch-a")!.AnchorValid, Is.True);
        });
    }

    [Test]
    public void ModTileInsertionRemapsTheAuthoringExtensionAtomically()
    {
        var document = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        document.EnableBranchAuthoring();
        document.AddBranch(BranchTrack.Create("branch-a", "分轨 1", 3,
            (JObject)document.SnapshotForPlayback().root));

        ChartRevision revision = document.ModRevision;
        Assert.That(document.ApplyModEdits(revision,
            new("Insert a tile", [new InsertAngles(1, [45])])), Is.EqualTo(EditResult.Applied));
        Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(4));
        document.Undo();
        Assert.That(document.FindBranch("branch-a")!.AnchorFloor, Is.EqualTo(3));
    }

    [Test]
    public void LegacyPathDataBranchSourceIsNormalizedToAngleData()
    {
        JObject authoring = new()
        {
            ["formatVersion"] = 1,
            ["kind"] = BranchWorkspaceData.Kind,
            ["main"] = BranchCompositionTests.MainChart(),
            ["branches"] = new JArray(new JObject
            {
                ["id"] = "legacy",
                ["name"] = "Legacy",
                ["anchorFloor"] = 1,
                ["source"] = new JObject
                {
                    ["settings"] = new JObject { ["bpm"] = 120, ["version"] = 19 },
                    ["pathData"] = "RRR",
                    ["actions"] = new JArray(),
                    ["decorations"] = new JArray(),
                },
            }),
        };
        JObject root = BranchCompositionTests.MainChart();
        root[BranchWorkspaceData.RootKey] = authoring;

        var document = EditorDocument.FromRoot(null, root);
        Assert.Multiple(() =>
        {
            Assert.That(document.Branches, Has.Count.EqualTo(1));
            Assert.That(document.Branches[0].Source["angleData"], Is.TypeOf<JArray>());
            Assert.That(document.Branches[0].Source["angleData"]!.Values<double>().ToArray(), Has.Length.EqualTo(3));
            Assert.That(document.Branches[0].Source["pathData"], Is.Null);
        });
    }

    [Test]
    public void BranchDocumentsRejectNestedBranchCreationAtTheDomainBoundary()
    {
        var branch = EditorDocument.CreateBranchDocument(null,
            new JObject
            {
                ["settings"] = new JObject { ["bpm"] = 120, ["version"] = 19 },
                ["angleData"] = new JArray(),
                ["actions"] = new JArray(),
                ["decorations"] = new JArray(),
            });

        Assert.Multiple(() =>
        {
            Assert.That(branch.IsBranchDocument, Is.True);
            Assert.Throws<InvalidOperationException>(() => branch.EnableBranchAuthoring());
            Assert.Throws<InvalidOperationException>(() => branch.AddBranch(
                BranchTrack.Create("nested", "Nested", 0, (JObject)branch.SnapshotForPlayback().root)));
        });
    }

    [Test]
    public async Task CompatibleExportUsesTheBakedOuterChartAndRemovesAuthoringData()
    {
        var document = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        document.EnableBranchAuthoring();
        BranchTrack branch = BranchTrack.Create("branch-a", "分轨 1", 1,
            (JObject)document.SnapshotForPlayback().root);
        branch.Source["settings"]!["bpm"] = 240;
        branch.Source["angleData"] = new JArray(0);
        document.AddBranch(branch);

        CompatibleChart result = await CompatibleChartExport.CreateAsync(
            document.SnapshotForOutput(), [], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Level.angles, Does.Contain(999d));
            Assert.That(result.Level.root[BranchWorkspaceData.RootKey], Is.Null);
            Assert.That(result.Notices, Does.Not.Contain(BranchWorkspaceData.RootKey));
        });
    }

    [Test]
    public void BranchHitsoundVolumePersistsIndependently()
    {
        string path = Path.Combine(_directory.FullName, "volumes.adofai");
        var document = EditorDocument.FromRoot(path, BranchCompositionTests.MainChart());
        document.EnableBranchAuthoring();
        BranchTrack branch = BranchTrack.Create("branch-a", "分轨 1", 1,
            (JObject)document.SnapshotForPlayback().root) with { HitsoundVolume = 73 };
        document.AddBranch(branch);
        document.Save(path);

        var reopened = new EditorDocument(path);
        Assert.That(reopened.FindBranch("branch-a")!.HitsoundVolume, Is.EqualTo(73));
    }

    [Test]
    public void SetSpeedIsAllowedAtBranchFloorZeroButNotMainFloorZero()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BranchEventRules.AllowsFirstFloorEvent(false, false, "SetSpeed"), Is.False);
            Assert.That(BranchEventRules.AllowsFirstFloorEvent(true, false, "SetSpeed"), Is.True);
            Assert.That(BranchEventRules.AllowsFirstFloorEvent(true, false, "Twirl"), Is.False);
            Assert.That(BranchEventRules.AllowsFirstFloorEvent(false, true, "Twirl"), Is.True);
        });
    }

    [Test]
    public void BranchFloorZeroSetSpeedPersistsWithoutCreatingAMainEvent()
    {
        string path = Path.Combine(_directory.FullName, "branch-bpm.adofai");
        var main = EditorDocument.FromRoot(path, BranchCompositionTests.MainChart());
        main.EnableBranchAuthoring();
        BranchTrack branch = BranchTrack.Create("branch-a", "分轨 1", 1,
            (JObject)main.SnapshotForPlayback().root) with
        {
            Source = new JObject
            {
                ["settings"] = new JObject { ["bpm"] = 120, ["pitch"] = 100, ["version"] = 19 },
                ["angleData"] = new JArray(0, 0),
                ["actions"] = new JArray(),
                ["decorations"] = new JArray(),
            },
        };
        main.AddBranch(branch);
        var branchDocument = EditorDocument.CreateBranchDocument(path, branch.Source);
        Assert.That(branchDocument.Add(new JObject
        {
            ["floor"] = 0,
            ["eventType"] = "SetSpeed",
            ["speedType"] = "Bpm",
            ["beatsPerMinute"] = 180,
            ["bpmMultiplier"] = 1,
            ["angleOffset"] = 0,
        }, decoration: false), Is.True);
        main.CommitBranchSource("branch-a", (JObject)branchDocument.SnapshotForPlayback().root);
        SharpFAI.Serialization.Level timed = branchDocument.SnapshotForPlayback();
        Assert.That(LevelRenderer.BuildTimeline(timed, timed.CreateFloors(), editor: true).FloorBpms[0],
            Is.EqualTo(180).Within(.0001));
        main.Save(path);

        var reopened = new EditorDocument(path);
        Assert.Multiple(() =>
        {
            Assert.That(reopened.SnapshotForPlayback().actions.OfType<JObject>()
                .Count(item => EditorDocument.Type(item) == "SetSpeed"), Is.Zero);
            Assert.That(reopened.Branches[0].Source["actions"]!.OfType<JObject>().Single()
                .Value<string>("eventType"), Is.EqualTo("SetSpeed"));
            Assert.That(reopened.Branches[0].Source["actions"]![0]!.Value<int>("floor"), Is.Zero);
        });
    }
}
