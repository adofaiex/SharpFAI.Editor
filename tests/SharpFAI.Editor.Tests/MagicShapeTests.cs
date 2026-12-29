using System.Text.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Mods;
using SharpFAI.MagicShapeMultiply;
using SharpFAI.ModApi;
using SharpFAI.Player.ModSupport;
using Direction = SharpFAI.MagicShapeMultiply.Direction;

namespace SharpFAI.Editor.Tests;

public sealed class MagicShapeTests
{
    private static EditorDocument Chart(params double[] angles) => EditorDocument.FromRoot(null, new JObject
    {
        ["angleData"] = new JArray(angles),
        ["settings"] = new JObject { ["bpm"] = 120 },
        ["actions"] = new JArray(),
        ["decorations"] = new JArray()
    });

    private static void Apply(EditorDocument chart, int first, int last, ShapeOptions options)
    {
        var view = chart.ModView(last, true, (first, last));
        var plan = ShapePlanner.Plan(view, first, last, options);
        Assert.That(chart.ApplyModEdits(view.Revision, plan), Is.EqualTo(EditResult.Applied));
    }

    [Test]
    public void FixedBeatUsesTravelAndRespectsTwirlOrder()
    {
        var chart = Chart(0, 270, 270);
        Apply(chart, 1, 2, new(Operation.Beat, 120, Direction.Inner, Relative: true, TwirlFirst: true));
        Assert.That(chart.Events(1).Select(EditorDocument.Type), Is.EqualTo(new[] { "Twirl", "SetSpeed" }));
        Assert.That((double)chart.Events(1)[1]["bpmMultiplier"]!, Is.EqualTo(.5));
        Assert.That((double)chart.Events(2)[0]["bpmMultiplier"]!, Is.EqualTo(2));
        chart.Undo();
        Assert.That(chart.Events(1), Is.Empty);
        Assert.That(chart.Events(2), Is.Empty);
    }

    [Test]
    public void MultiplierTracksInheritedTempoAndOffsetChanges()
    {
        var chart = Chart(0, 0, 0, 0, 0);
        chart.Add(JObject.Parse("{floor:1,eventType:'SetSpeed',beatsPerMinute:150}"), false);
        chart.Add(JObject.Parse("{floor:2,eventType:'SetSpeed',speedType:'Multiplier',bpmMultiplier:2,angleOffset:90}"), false);
        chart.Add(JObject.Parse("{floor:3,eventType:'SetSpeed',beatsPerMinute:80}"), false);
        chart.Add(JObject.Parse("{floor:3,eventType:'Bookmark'}"), false);
        Apply(chart, 2, 3, new(Operation.Multiply, 2));
        Assert.That(chart.Events(2).Select(e => (double)e["beatsPerMinute"]!), Is.EqualTo(new[] { 300d, 600d }));
        Assert.That((double)chart.Events(2)[1]["angleOffset"]!, Is.EqualTo(90));
        Assert.That((double)chart.Events(3).Last()["beatsPerMinute"]!, Is.EqualTo(160));
        Assert.That(EditorDocument.Type(chart.Events(3).First()), Is.EqualTo("Bookmark"));
        Assert.That(chart.Events(4), Is.Empty);
    }

    [Test]
    public void CreateKeepsMidspinAndShiftsFollowingEvents()
    {
        var chart = Chart(0, 999, 90, 45);
        chart.Add(JObject.Parse("{floor:4,eventType:'Bookmark'}"), false);
        Apply(chart, 1, 3, new(Operation.Create, 4));
        Assert.That(Enumerable.Range(4, 9).Select(chart.ModViewAngle),
            Is.EqualTo(new double[] { 270, 999, 0, 180, 999, 270, 90, 999, 180 }));
        Assert.That(chart.Events(13), Has.Count.EqualTo(1));
        chart.Undo();
        Assert.That(chart.LastFloor, Is.EqualTo(4));
        Assert.That(chart.Events(4), Has.Count.EqualTo(1));
    }

    [Test]
    public void ReshapeRetainsAnchorsAndCorrectsExtraTurns()
    {
        var chart = Chart(0, 0, 0, 90);
        chart.Add(JObject.Parse("{floor:2,eventType:'Bookmark'}"), false);
        Assert.Throws<InvalidDataException>(() => Apply(chart, 1, 3, new(Operation.Reshape, .25)));
        Assert.That(chart.Events(1), Is.Empty);
        Apply(chart, 1, 3, new(Operation.Reshape, .25, Correction: "Forward"));
        Assert.That(chart.ModViewAngle(2), Is.EqualTo(180));
        Assert.That(chart.ModViewAngle(3), Is.Zero);
        Assert.That(chart.ModViewAngle(4), Is.EqualTo(90));
        Assert.That((int)chart.Events(1).Single()["duration"]!, Is.EqualTo(2));
        Assert.That(EditorDocument.Type(chart.Events(2).First()), Is.EqualTo("Bookmark"));
        chart.Undo();
        Assert.That(chart.ModViewAngle(2), Is.Zero);
        Assert.That(chart.Events(1), Is.Empty);
        chart.Redo();
        Assert.That(chart.ModViewAngle(2), Is.EqualTo(180));
    }

    [TestCase("Pause")]
    [TestCase("Hold")]
    [TestCase("FreeRoam")]
    public void IncompatibleTimingLeavesChartUntouched(string type)
    {
        var chart = Chart(0, 90, 0);
        chart.Add(new JObject { ["floor"] = 2, ["eventType"] = type }, false);
        var revision = chart.ModRevision;
        Assert.Throws<InvalidDataException>(() => Apply(chart, 1, 2, new(Operation.Beat, 180)));
        Assert.That(chart.ModRevision, Is.EqualTo(revision));
    }

    [Test]
    public void ReplaceRejectsInvalidInputAtomically()
    {
        var chart = Chart(0, 90);
        foreach (var invalid in new[] { new ReplaceAngles(1, [999]), new ReplaceAngles(2, [double.NaN]),
                     new ReplaceAngles(2, [0, 45]), new ReplaceAngles(0, [90]) })
            Assert.That(chart.ApplyModEdits(chart.ModRevision, new("invalid", [new ReplaceAngles(1, [45]), invalid])),
                Is.EqualTo(EditResult.Invalid));
        Assert.That(chart.ModViewAngle(1), Is.Zero);
    }

    [Test]
    public async Task ManualEndFollowsLastFloorAndRestoresNumber()
    {
        var chart = Chart(0, 90, 180);
        await using var window = new ShapeWindow(new Commit(chart));
        IReadOnlyList<UiNode> Build() => window.Build(new(new(chart.ModView(2, false, (1, 2)),
            new(PlaybackMode.Edit, 0, 0, 2, false)), true));
        UiTrackPreview Preview() => Build().OfType<UiTrackPreview>().Single();
        ValueTask Set<T>(string id, T value) => window.HandleAsync(new(id, JsonSerializer.SerializeToElement(value)), default);

        await Set("mode", (int)Operation.Create);
        Build();
        await Set("manual", true);
        await Set("toEnd", true);
        Assert.That(Preview().AfterFloor, Is.EqualTo(3));
        chart.InsertTiles(3, [270]);
        Assert.That(Preview().AfterFloor, Is.EqualTo(4));
        Assert.That(Preview().Angles, Has.Count.EqualTo(12));
        chart.Undo();
        Assert.That(Preview().AfterFloor, Is.EqualTo(3));
        await Set("toEnd", false);
        Assert.That(Preview().AfterFloor, Is.EqualTo(2));
        await Set("last", "终点");
        Assert.That(Preview().AfterFloor, Is.EqualTo(3));
        await window.HandleAsync(new("apply"), default);
        Assert.That(chart.LastFloor, Is.EqualTo(12));
    }

    [Test]
    public async Task BundledModStartsDisabledAndRemembersExplicitActivation()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        const string id = "com.sharpfai.magic-shape-multiply";
        var chart = Chart(0, 90);
        var package = Path.Combine(AppContext.BaseDirectory, "ModFixtures", "SharpFAI.MagicShapeMultiply.sharpfaimod");
        using var archive = System.IO.Compression.ZipFile.OpenRead(package);
        using var stream = archive.GetEntry("SharpFAI.MagicShapeMultiply.json")!.Open();
        using var manifest = JsonDocument.Parse(stream);
        var version = manifest.RootElement.GetProperty("version").GetString()!;
        System.IO.Compression.ZipFile.ExtractToDirectory(package, Path.Combine(root.Path, "packages", id, version));
        object? Service(Type type) => type == typeof(IChartEdits) ? new Commit(chart) : null;
        await using (var host = new ModHost(UiHost.Editor, root.Path) { ExternalService = Service })
        {
            host.Culture = () => System.Globalization.CultureInfo.GetCultureInfo("zh-Hans");
            await host.InitializeAsync();
            await host.RefreshAsync();
            Assert.That(host.Catalog.Single().Enabled, Is.False);
            Assert.That(host.Entries<RegisteredCommand>(UiHost.Editor), Is.Empty);
            await host.EnableAsync(id);
            var command = host.Entries<RegisteredCommand>(UiHost.Editor).Single();
            Assert.That(command.Text(command.Value.Descriptor.TitleKey), Is.EqualTo("MagicShapeMultiply"));
            var window = host.Entries<RegisteredWindow>(UiHost.Editor).Single();
            Assert.That(window.Text(window.Value.Descriptor.TitleKey), Is.EqualTo("MagicShapeMultiply"));
        }
        await using var restarted = new ModHost(UiHost.Editor, root.Path) { ExternalService = Service };
        await restarted.InitializeAsync();
        Assert.That(restarted.Catalog.Single().Enabled, Is.True);
    }

    [Test]
    public async Task PackageOpensWithSelectionAndCommitsPreview()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        await using var host = new ModHost(UiHost.Editor, root.Path);
        var chart = Chart(0, 90);
        host.ExternalService = type => type == typeof(IChartEdits) ? new Commit(chart) : null;
        await host.InstallAsync(Path.Combine(AppContext.BaseDirectory, "ModFixtures", "SharpFAI.MagicShapeMultiply.sharpfaimod"));
        await host.EnableAsync("com.sharpfai.magic-shape-multiply");
        Assert.That(host.Entries<RegisteredCommand>(UiHost.Editor).Single().Value.Descriptor.Shortcut, Is.EqualTo("Ctrl+M"));
        await using var window = host.Entries<RegisteredWindow>(UiHost.Editor).Single().Value.Create();
        await window.HandleAsync(new("mode", JsonSerializer.SerializeToElement(3)), default);
        var nodes = window.Build(new(new(chart.ModView(2, false, (1, 2)), new(PlaybackMode.Edit, 0, 0, 2, false)), true));
        var preview = nodes.OfType<UiTrackPreview>().Single();
        Assert.That(chart.LastFloor, Is.EqualTo(2));
        await window.HandleAsync(new("apply"), default);
        Assert.That(Enumerable.Range(3, 6).Select(chart.ModViewAngle), Is.EqualTo(preview.Angles));
    }

    private sealed class Commit(EditorDocument chart) : IChartEdits
    {
        public ValueTask<EditResult> CommitAsync(ChartRevision expected, ChartEditRequest edit, CancellationToken token)
            => ValueTask.FromResult(chart.ApplyModEdits(expected, edit));
    }
}
