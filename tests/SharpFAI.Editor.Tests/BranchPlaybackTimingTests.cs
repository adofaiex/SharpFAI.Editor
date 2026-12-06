using NUnit.Framework;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Audio;
using SharpFAI.Serialization;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class BranchPlaybackTimingTests
{
    [Test]
    public void BranchWaitsBeforeItsAnchorAndStartsAtLocalZero()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BranchPlaybackTiming.LocalTime(8, 10), Is.EqualTo(-2));
            Assert.That(BranchPlaybackTiming.LocalTime(10, 10), Is.Zero);
            Assert.That(BranchPlaybackTiming.LocalTime(13.25, 10), Is.EqualTo(3.25));
        });
    }

    [Test]
    public void LocalTimeIsMappedOntoTheBranchRenderersOwnCountdownOrigin()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BranchPlaybackTiming.RendererTime(-2, -1), Is.EqualTo(-2));
            Assert.That(BranchPlaybackTiming.RendererTime(-2, 0), Is.EqualTo(-2));
            Assert.That(BranchPlaybackTiming.RendererTime(-2, 3.25), Is.EqualTo(1.25));
        });
    }

    [Test]
    public void SelectedBranchTileUsesItsExactSongTimeAndCanStartAtTheTail()
    {
        double[] branch = [-2, -1.75, -1.0];
        var (start, end) = BranchPlaybackTiming.SelectionWindow(12.1, branch, 1);
        Assert.Multiple(() =>
        {
            Assert.That(start, Is.EqualTo(12.35).Within(1e-9));
            Assert.That(end, Is.EqualTo(13.1).Within(1e-9));
            Assert.That(BranchPlaybackTiming.SelectionWindow(12.1, branch, 2).End, Is.EqualTo(13.101).Within(1e-9));
            Assert.That(BranchPlaybackTiming.SelectionWindow(-1, branch, 0).Start, Is.Zero);
        });
    }

    [Test]
    public void FloorLookupUsesTheLastEntryAtOrBeforeTheRenderedTime()
    {
        double[] entries = [-2, -1, 0, .5, 1.5];
        Assert.Multiple(() =>
        {
            Assert.That(BranchPlaybackTiming.FloorAt(entries, -99), Is.Zero);
            Assert.That(BranchPlaybackTiming.FloorAt(entries, -1), Is.EqualTo(1));
            Assert.That(BranchPlaybackTiming.FloorAt(entries, .75), Is.EqualTo(3));
            Assert.That(BranchPlaybackTiming.FloorAt(entries, 99), Is.EqualTo(4));
        });
    }

    [Test]
    public void OnlyCoincidentBranchHitsAreSelectedForTheAudioDelay()
    {
        double[] branch = [-2, -1.5, -1, 0, 1];
        double[] main = [0, .5, 1, 1.5, 2];

        Assert.Multiple(() =>
        {
            Assert.That(BranchPlaybackTiming.FindCoincidentHits(branch, main, .25), Is.Empty);
            Assert.That(BranchPlaybackTiming.FindCoincidentHits(branch, main, .5), Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(BranchPlaybackTiming.FindCoincidentHits(branch, main, .499999), Is.EqualTo(new[] { 0, 1, 2 }));
        });
    }

    [Test]
    public void DelayMovesOnlyTheSelectedAudioHitsByOneMillisecondAtPlaybackSpeed()
    {
        double[] floors = [0, .5, 1];
        var preview = HitsoundSynth.SynthesizeTimeline(floors, 2, includeFirstFloorHit: true,
            delayedFloors: new HashSet<int> { 0, 2 });
        var expected = HitsoundSynth.SynthesizeTimeline([.002, .5, 1.002], 2, includeFirstFloorHit: true);
        Assert.Multiple(() =>
        {
            Assert.That(preview!.Pcm, Is.EqualTo(expected!.Pcm));
            Assert.That(floors, Is.EqualTo(new[] { 0d, .5, 1 }));
        });
    }

    [Test]
    public void PreviewHasNoCountdownOrMusicAndUsesIndependentHitsounds()
    {
        JObject settings = new()
        {
            ["offset"] = 750,
            ["separateCountdownTime"] = true,
            ["countdownTicks"] = 4,
            ["songFilename"] = "music.ogg",
            ["hitsound"] = "None",
            ["hitsoundVolume"] = 0,
        };

        BranchPlaybackTiming.ConfigurePreviewSettings(settings);

        Assert.Multiple(() =>
        {
            Assert.That(settings.Value<int>("offset"), Is.Zero);
            Assert.That(settings.Value<bool>("separateCountdownTime"), Is.False);
            Assert.That(settings.Value<int>("countdownTicks"), Is.Zero);
            Assert.That(settings["songFilename"], Is.Null);
            Assert.That(settings.Value<string>("hitsound"), Is.EqualTo("Kick"));
            Assert.That(settings.Value<int>("hitsoundVolume"), Is.EqualTo(100));
        });
    }

    [Test]
    public void NormalizedSnapshotStartsWithTheFirstBranchTileAtZero()
    {
        JObject root = BranchCompositionTests.MainChart();
        ((JObject)root["settings"]!)["offset"] = 750;
        ((JObject)root["settings"]!)["pitch"] = 100;
        ((JObject)root["settings"]!)["countdownTicks"] = 4;
        ((JObject)root["settings"]!)["separateCountdownTime"] = true;
        var level = new Level(root.ToObject<Dictionary<string, object>>()!);
        BranchPlaybackTiming.ConfigurePreviewSettings((JObject)level.root["settings"]!);

        LevelRenderer.PlaybackTimeline timing =
            LevelRenderer.BuildTimeline(level, level.CreateFloors(), editor: true);

        Assert.That(timing.EntryTimes[0], Is.Zero);
    }

    [Test]
    public void BranchHitSynthesisCanIncludeTheFirstFloor()
    {
        double[] entries = [0, .5, 1];

        Assert.Multiple(() =>
        {
            Assert.That(HitsoundSynth.HitsoundTimes(entries), Is.EqualTo(new[] { .5, 1 }));
            Assert.That(HitsoundSynth.HitsoundTimes(entries, includeFirstFloorHit: true),
                Is.EqualTo(new[] { 0, .5, 1 }));
        });
    }

    [Test]
    public void AOneTileBranchStillProducesItsFloorZeroHit()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HitsoundSynth.SynthesizeTimeline([0], 1), Is.Null);
            Assert.That(HitsoundSynth.SynthesizeTimeline([0], 1, includeFirstFloorHit: true), Is.Not.Null);
        });
    }
}
