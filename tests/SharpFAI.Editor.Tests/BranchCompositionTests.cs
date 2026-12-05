using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.ChartComposition;
using SharpFAI.Framework;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Serialization;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class BranchCompositionTests
{
    [Test]
    public void ByTimeComposesBranchAtItsAnchorAndKeepsMainTimesStable()
    {
        JObject main = MainChart();
        BranchCompositionSource branch = Branch("branch-a", 1, [0, 0]);
        branch.Source["settings"]!["bpm"] = 240;

        BranchCompositionResult result = ChartComposer.Compose(main,
            [branch], new BranchCompositionOptions(KeepBpm: true));

        var angles = result.Chart["angleData"]!.Values<double>().ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(angles, Does.Contain(999));
            Assert.That(result.Chart["decorations"], Is.TypeOf<JArray>());
            Assert.That(((JArray)result.Chart["decorations"]!).Count, Is.GreaterThan(0));
            Assert.That(result.Statistics.InsertedMidspins, Is.GreaterThan(0));
            Assert.That(result.Chart["sharpFaiAuthoring"], Is.Null);
            Assert.That(main["angleData"]!.Values<double>(), Is.EqualTo(new[] { 0d, 0d, 0d, 0d }));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BranchCollisionsUseMainHitsAndKeepIndependentOnsets(bool keepBpm)
    {
        BranchCompositionSource branch = Branch("branch-a", 1, [0, 0]);
        branch.Source["settings"]!["bpm"] = 240;
        BranchCompositionResult result = ChartComposer.Compose(MainChart(), [branch],
            new BranchCompositionOptions(KeepBpm: keepBpm));

        JArray decorations = (JArray)result.Chart["decorations"]!;
        int DecorationFloor(int index) => decorations.OfType<JObject>().Single(item =>
            item.Value<string>("tag")!.EndsWith($"branch_1_{index}", StringComparison.Ordinal)).Value<int>("floor");
        Assert.Multiple(() =>
        {
            Assert.That(result.Statistics.SharedCollisionAnchors, Is.EqualTo(2));
            Assert.That(result.Statistics.InsertedMidspins, Is.EqualTo(1));
            Assert.That(DecorationFloor(0), Is.EqualTo(result.MainFloorMap[1]));
            Assert.That(DecorationFloor(1), Is.EqualTo(result.TimeAnchors.Values.Single()));
            Assert.That(DecorationFloor(2), Is.EqualTo(result.MainFloorMap[2]));
            var hits = ((JArray)result.Chart["actions"]!).OfType<JObject>()
                .Where(item => item.Value<string>("eventType") == "PlaySound").ToArray();
            Assert.That(hits.Select(item => item.Value<int>("floor")),
                Is.EqualTo(new[] { result.MainFloorMap[1], result.MainFloorMap[2] }));
            Assert.That(hits.Select(item => item.Value<int>("offset")), Is.All.EqualTo(-1));
        });
    }

    [Test]
    public void FullyCoincidentBranchesKeepTheMainRouteAndStartHidden()
    {
        JObject main = MainChart();
        var result = ChartComposer.Compose(main, [Branch("branch-a", 1, [0, 0])]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Chart["angleData"], Is.EqualTo(main["angleData"]));
            Assert.That(result.Statistics.SharedCollisionAnchors, Is.EqualTo(3));
            Assert.That(result.Statistics.AddedGameplayInputs, Is.Zero);
            Assert.That(((JArray)result.Chart["actions"]!).OfType<JObject>().Any(item =>
                item.Value<string>("tag") == "sharpfai_branch_all" && item.Value<bool?>("visible") == false), Is.True);
        });
    }

    [Test]
    public void ABranchMidspinDoesNotRestartTheAutomaticCameraFollow()
    {
        JObject main = MainChart();
        BranchCompositionSource branch = Branch("branch-a", 1, [0, 0]);
        branch.Source["settings"]!["bpm"] = 240;
        BranchCompositionResult result = ChartComposer.Compose(main, [branch]);
        var (originalFloors, originalTimeline, _) = Read(main);
        var (mergedFloors, mergedTimeline, events) = Read(result.Chart);
        var settings = new LevelPlaybackSettings { CameraRelativeTo = EventEnums.CamMovementType.Player };
        float spacing = Floor.length * 2;
        var expected = new CameraFollowTimeline(originalFloors, originalTimeline, settings, spacing);
        var actual = LevelRenderer.BuildCameraTimeline(events, mergedFloors, mergedTimeline, settings, spacing);
        double split = result.TimeAnchors.Keys.Single();
        Assert.That(actual, Is.Not.Null);
        foreach (double time in new[] { split - .01, split, split + .1, split + .4 })
            Assert.That((actual!.Evaluate(time, 100).Position - expected.Follow(time, null)).Length, Is.LessThan(.01f));

        static (List<Floor>, LevelRenderer.PlaybackTimeline, PlaybackEvent[]) Read(JObject root)
        {
            var level = new Level(root.ToObject<Dictionary<string, object>>()!);
            var core = FloorCoreEvents.Read(level);
            var floors = level.CreatePlaybackFloors(core);
            var events = PlaybackEventBinder.BindForEditor(level);
            return (floors, LevelRenderer.BuildTimeline(level, floors, events, core), events);
        }
    }

    [Test]
    public void MainTrackCopiesRespectTheSameRadiusChangesAsThePlanets()
    {
        JObject main = MainChart();
        ((JArray)main["actions"]!).Add(new JObject
        {
            ["floor"] = 1, ["eventType"] = "ScaleRadius", ["scale"] = 150,
        });
        JObject composed = ChartComposer.Compose(main, [Branch("branch-a", 1, [0])]).Chart;
        var copies = ((JArray)composed["decorations"]!).OfType<JObject>()
            .Where(item => item.Value<string>("tag") == "sharpfai_main_track_copy").ToArray();
        Assert.That(copies.Select(item => item["position"]![0]!.Value<double>()),
            Is.EqualTo(new[] { 0d, 1.5, 3d, 4.5, 6d }));
    }

    [Test]
    public void ByFloorConsumesTwoMidspinSlotsPerBranchTile()
    {
        JObject main = MainChart();
        BranchCompositionSource branch = Branch("branch-a", 1, [180, 0]);

        BranchCompositionResult result = ChartComposer.Compose(main,
            [branch], new BranchCompositionOptions(BranchTimeMode.ByFloor, HidePlayableTrack: false));

        var angles = result.Chart["angleData"]!.Values<double>().ToArray();
        Assert.That(angles.Count(angle => angle == 999), Is.EqualTo(6));
        Assert.That(result.Statistics.BranchFloorCount, Is.EqualTo(3));
    }

    [Test]
    public void InvalidAnchorReturnsStructuredDiagnostics()
    {
        var error = Assert.Throws<CompositionException>(() => ChartComposer.Compose(MainChart(),
            [Branch("branch-a", 0, [180])]));

        Assert.That(error!.Diagnostics.Single().Code, Is.EqualTo("branch.anchor.invalid"));
    }

    [Test]
    public void CompactTwirlTokensRemainValidAfterRemapping()
    {
        JObject main = MainChart();
        ((JArray)main["actions"]!).Add(TwirlEventToken.Create(2));

        BranchCompositionSource branch = Branch("branch-a", 1, [0]);
        branch.Source["settings"]!["bpm"] = 240;
        BranchCompositionResult result = ChartComposer.Compose(main, [branch]);

        JToken twirl = ((JArray)result.Chart["actions"]!).Single(item =>
            TwirlEventToken.TryGetFloor(item, out _));
        Assert.Multiple(() =>
        {
            Assert.That(twirl, Is.TypeOf<JRaw>());
            Assert.That(TwirlEventToken.TryGetFloor(twirl, out int floor), Is.True);
            Assert.That(floor, Is.GreaterThan(2));
        });
    }

    [Test]
    public void ModEventAnchorsUseTheSameInsertionMapAsChartEvents()
    {
        JObject main = MainChart();
        main["sharpFaiMods"] = new JObject
        {
            ["formatVersion"] = 1,
            ["events"] = new JArray(new JObject
            {
                ["id"] = "mod-event",
                ["type"] = "example.effect",
                ["schemaVersion"] = 1,
                ["anchor"] = new JObject { ["floor"] = 2, ["angleOffsetDegrees"] = 0 },
                ["payload"] = new JObject(),
            }),
        };

        BranchCompositionSource branch = Branch("branch-a", 1, [0]);
        branch.Source["settings"]!["bpm"] = 240;
        BranchCompositionResult result = ChartComposer.Compose(main, [branch]);

        int floor = result.Chart["sharpFaiMods"]!["events"]![0]!["anchor"]!.Value<int>("floor");
        Assert.That(floor, Is.GreaterThan(2));
    }

    internal static JObject MainChart() => new()
    {
        ["settings"] = new JObject
        {
            ["bpm"] = 120,
            ["offset"] = 0,
            ["countdownTicks"] = 0,
            ["separateCountdownTime"] = false,
            ["version"] = 19,
            ["trackColor"] = "debb7b",
        },
        ["angleData"] = new JArray(0, 0, 0, 0),
        ["actions"] = new JArray(),
        ["decorations"] = new JArray(),
    };

    internal static BranchCompositionSource Branch(string id, int anchor, IEnumerable<double> angles) =>
        new(id, id, anchor, true, new JObject
        {
            ["settings"] = new JObject
            {
                ["bpm"] = 120,
                ["offset"] = 0,
                ["countdownTicks"] = 0,
                ["separateCountdownTime"] = false,
                ["version"] = 19,
                ["trackColor"] = "63a9ff",
            },
            ["angleData"] = new JArray(angles),
            ["actions"] = new JArray(),
            ["decorations"] = new JArray(),
        }, new());
}
