using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

public sealed class SpeedCurveTests
{
    [TestCase(1, 0)]
    [TestCase(2, 4)]
    public void DiscreteModesPersistAndGenerateAtTheirRequestedIntervals(int modeValue, int ease)
    {
        var mode = (SpeedCurveMode)modeValue;
        var doc = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        var curve = new SpeedCurve(1, 3, [new(0, 100), new(1, 200)])
        {
            Mode = mode, Ease = ease, BeatStep = .75
        };
        doc.ApplySpeedCurve(curve);
        var restored = EditorDocument.FromRoot(null, JObject.Parse(doc.BuildRootForWrite().ToString()))
            .FindSpeedCurve(1, 3)!;
        Assert.That(restored.Mode, Is.EqualTo(mode));
        Assert.That(restored.BeatStep, Is.EqualTo(.75));
        Assert.That(restored.Ease, Is.EqualTo(ease));
        if (mode == SpeedCurveMode.Beats)
        {
            Assert.That(doc.SpeedEventCount(1, 3), Is.EqualTo(4));
            Assert.That(doc.Events(1)[1].Value<double>("angleOffset"), Is.EqualTo(135).Within(.0001));
            Assert.That(doc.Events(2).Single().Value<double>("angleOffset"), Is.EqualTo(90).Within(.0001));
        }
        else
        {
            Assert.That(doc.SpeedEventCount(1, 3), Is.EqualTo(3));
            Assert.That(doc.Events(2).Single().Value<double>("beatsPerMinute"), Is.EqualTo(125));
        }
        doc.ApplySpeedCurve(restored with { Mode = SpeedCurveMode.Tiles });
        Assert.That(doc.SpeedEventCount(1, 3), Is.EqualTo(3));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExistingSpeedEventsBlockCreationWithoutChangingTheDocument(bool disabled)
    {
        var root = BranchCompositionTests.MainChart();
        ((JArray)root["actions"]!).Add(new JObject
        {
            ["floor"] = 2, ["eventType"] = "SetSpeed", ["beatsPerMinute"] = 180, ["active"] = !disabled
        });
        var doc = EditorDocument.FromRoot(null, root);
        Assert.That(doc.HasSpeedCurveConflict(1, 3), Is.True);
        Assert.Throws<InvalidOperationException>(() => doc.ApplySpeedCurve(new(1, 3, [new(0, 120), new(1, 240)])));
        Assert.That(doc.Modified, Is.False);
        Assert.That(JToken.DeepEquals(root, doc.BuildRootForWrite()), Is.True);
    }

    [Test]
    public void EnvelopeRegionFollowsTileInsertionDeletionAndUndo()
    {
        var doc = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        doc.ApplySpeedCurve(new(1, 3, [new(0, 120), new(1, 240)]));
        doc.InsertTiles(0, [0]);
        Assert.That(doc.FindSpeedCurve(2, 4), Is.Not.Null);
        doc.DeleteTiles(1, 1);
        Assert.That(doc.FindSpeedCurve(1, 3), Is.Not.Null);
        doc.Undo();
        Assert.That(doc.FindSpeedCurve(2, 4), Is.Not.Null);
        doc.Undo();
        Assert.That(doc.FindSpeedCurve(1, 3), Is.Not.Null);
        doc.DeleteTiles(1, 4);
        Assert.That(doc.FindSpeedCurve(1, 3), Is.Null);
        doc.Undo();
        Assert.That(doc.FindSpeedCurve(1, 3), Is.Not.Null);
    }

    [TestCase("Pause", "duration", 1)]
    [TestCase("Hold", "duration", 2)]
    [TestCase("Twirl", "", 0)]
    [TestCase("MultiPlanet", "planets", "ThreePlanets")]
    public void SamplesUsePlayableTimeWithCoreEvents(string type, string field, object value)
    {
        var root = BranchCompositionTests.MainChart();
        var action = new JObject { ["floor"] = 1, ["eventType"] = type };
        if (field.Length > 0) action[field] = JToken.FromObject(value);
        ((JArray)root["actions"]!).Add(action);
        var doc = EditorDocument.FromRoot(null, root);
        var original = FloorTimingCalculator.Calculate(doc.SnapshotForPlayback());
        double beats = (original[3].EntryTime - original[1].EntryTime) * 2;
        var curve = new SpeedCurve(1, 3, [new(0, 90, -.6), new(.4, 150, .8), new(1, 200)]);
        doc.ApplySpeedCurve(curve);
        var timing = FloorTimingCalculator.Calculate(doc.SnapshotForPlayback());
        double ms = (timing[3].EntryTime - timing[1].EntryTime) * 1000;
        Assert.That(ms, Is.EqualTo(beats * 60000 / curve.AverageBpm).Within(2));
        Assert.That(doc.Events(1).Any(e => EditorDocument.Type(e) == type), Is.True);
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public void MillisecondEnvelopeSurvivesReloadAndCanBeReplacedAndUndone(bool branch, int start)
    {
        var root = BranchCompositionTests.MainChart();
        root["sharpfai"] = new JObject { ["keep"] = true };
        var doc = EditorDocument.FromRoot(null, root, branch);
        int end = start + 2;
        var curve = new SpeedCurve(start, end, [new(0, 60), new(.5, 120, .5), new(1, 180)]);
        int count = doc.ApplySpeedCurve(curve);
        var timing = FloorTimingCalculator.Calculate(doc.SnapshotForPlayback());
        double ms = (timing[end].EntryTime - timing[start].EntryTime) * 1000;
        Assert.That(ms, Is.EqualTo(120000 / curve.AverageBpm).Within(1.5));
        Assert.That(count, Is.EqualTo(ms).Within(4));
        Assert.That(doc.Events(start)[1].Value<double>("angleOffset"), Is.EqualTo(.18).Within(.00001));
        Assert.That(doc.Events(end).Single().Value<double>("beatsPerMinute"), Is.EqualTo(180));
        var saved = JObject.Parse(doc.BuildRootForWrite().ToString());
        var reopened = EditorDocument.FromRoot(null, saved, branch);
        Assert.That(reopened.FindSpeedCurve(start, end)?.Points, Is.EqualTo(curve.Points));
        doc.ApplySpeedCurve(new(start, end, [new(0, 240), new(1, 120)]));
        doc.Undo();
        Assert.That(doc.SpeedEventCount(start, end), Is.EqualTo(count));
        doc.Undo();
        Assert.That(JToken.DeepEquals(doc.BuildRootForWrite(), root), Is.True);
        doc.Redo();
        Assert.That(doc.FindSpeedCurve(start, end)?.Points, Is.EqualTo(curve.Points));
    }
}
