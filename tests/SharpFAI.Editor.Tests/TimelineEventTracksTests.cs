using ImGui4NET;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Timing;
using SharpFAI.Editor.Widgets;
using SharpFAI.Player.Engine;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

public sealed class TimelineEventTracksTests
{
    [Test]
    public void TimingLaneUsesTheSharedFloorTimingEventTypes()
    {
        var chart = new EditorDocument();
        string[] effects = ["ScaleRadius", "Bookmark", "AutoPlayTiles"];
        string[] types = [.. FloorTimingEvents.Names, .. effects];
        for (int i = 0; i < types.Length; i++)
            Assert.That(chart.Add(new JObject { ["floor"] = i, ["eventType"] = types[i] }, decoration: false), Is.True);
        var timing = new LevelRenderer.PlaybackTimeline
        {
            EntryTimes = Enumerable.Range(0, types.Length).Select(i => (double)i).ToArray(),
            FloorBpms = Enumerable.Repeat(120d, types.Length).ToArray(),
        };

        var tracks = TimelineEventTracks.Build(chart, timing, true, true, types.Length);
        Assert.That(tracks[0].Events.Select(item => item.Type), Is.EqualTo(FloorTimingEvents.Names));
        Assert.That(tracks[3].Events.Select(item => item.Type), Is.EqualTo(effects));
    }

    [Test]
    public void TracksFilterIndependentlyAndUseTheAuthoredTriggerTime()
    {
        var chart = new EditorDocument();
        var camera = JObject.Parse("""{"floor":2,"eventType":"MoveCamera","angleOffset":90}""");
        var filter = JObject.Parse("""{"floor":2,"eventType":"SetFilter","angleOffset":180,"disabled":{"angleOffset":true},"active":false}""");
        chart.Add(JObject.Parse("""{"floor":1,"eventType":"SetSpeed"}"""), decoration: false);
        chart.Add(camera, decoration: false);
        chart.Add(filter, decoration: false);
        chart.Add(JObject.Parse("""{"floor":0,"eventType":"AddDecoration"}"""), decoration: true);
        var timing = new LevelRenderer.PlaybackTimeline { EntryTimes = [-.5, 0, .5], FloorBpms = [120, 120, 240] };

        var full = TimelineEventTracks.Build(chart, timing, showTiming: true, showEffects: true, duration: 2);
        Assert.That(full.Select(track => track.Label), Is.EqualTo(new[]
            { "TimelineTimingEvents", "TimelineCameraEvents", "Decorations", "TimelineEffectEvents" }));
        Assert.That(full[0].Events.Single().Type, Is.EqualTo("SetSpeed"));
        Assert.That(full[1].Events.Single().Time, Is.EqualTo(.625));
        Assert.That(full[1].Events.Single().Source, Is.SameAs(camera));
        Assert.That(full[2].Events.Single().Time, Is.EqualTo(0));
        Assert.That(full[3].Events.Single().Time, Is.EqualTo(.5));
        Assert.That(full[3].Events.Single().Enabled, Is.False);
        Assert.That(TimelineEventTracks.Build(chart, timing, true, false, 2), Has.Length.EqualTo(1));
        Assert.That(TimelineEventTracks.Build(chart, timing, false, true, 2), Has.Length.EqualTo(3));
        Assert.That(TimelineEventTracks.Build(chart, timing, false, false, 2), Is.Empty);
    }

    [Test]
    public void DurationEventsUseBeatsAndPlaybackWindowsAndRespectDisabledValues()
    {
        var chart = new EditorDocument();
        var camera = JObject.Parse("""{"floor":0,"eventType":"MoveCamera","duration":4}""");
        var sound = JObject.Parse("""{"floor":1,"eventType":"PlaySound","playDuration":500}""");
        var disabled = JObject.Parse("""{"floor":2,"eventType":"MoveCamera","duration":8,"disabled":{"duration":true}}""");
        chart.Add(camera, decoration: false);
        chart.Add(sound, decoration: false);
        chart.Add(disabled, decoration: false);
        var timing = new LevelRenderer.PlaybackTimeline { EntryTimes = [0, 1, 2, 3], FloorBpms = [120, 120, 120, 120] };

        var effects = TimelineEventTracks.Build(chart, timing, showTiming: false, showEffects: true, duration: 5);
        var markers = effects.Single(track => track.Label == "TimelineCameraEvents").Events;
        Assert.That(markers.Single(item => item.Source == camera).Duration, Is.EqualTo(2).Within(1e-9));
        Assert.That(effects.Single(track => track.Label == "TimelineEffectEvents").Events
            .Single(item => item.Source == sound).Duration, Is.EqualTo(.5).Within(1e-9));
        Assert.That(markers.Single(item => item.Source == disabled).Duration, Is.Zero);
    }

    [Test]
    public void PersistentFiltersAndHallOfMirrorsCloseAtTheirStateChange()
    {
        var chart = new EditorDocument();
        var filterOn = JObject.Parse("""{"floor":0,"eventType":"SetFilterAdvanced","filter":"VHS"}""");
        var filterOff = JObject.Parse("""{"floor":2,"eventType":"SetFilterAdvanced","filter":"VHS","enabled":false}""");
        var mirrorsOn = JObject.Parse("""{"floor":1,"eventType":"HallOfMirrors"}""");
        var mirrorsOff = JObject.Parse("""{"floor":3,"eventType":"HallOfMirrors","enabled":false}""");
        chart.Add(filterOn, decoration: false);
        chart.Add(filterOff, decoration: false);
        chart.Add(mirrorsOn, decoration: false);
        chart.Add(mirrorsOff, decoration: false);
        var timing = new LevelRenderer.PlaybackTimeline { EntryTimes = [0, 1, 2, 3, 4], FloorBpms = [120, 120, 120, 120, 120] };
        var tracks = TimelineEventTracks.Build(chart, timing, showTiming: false, showEffects: true, duration: 5);
        var effects = tracks.Single(track => track.Label == "TimelineEffectEvents").Events;
        Assert.That(effects.Single(item => item.Source == filterOn).End, Is.EqualTo(2).Within(1e-9));
        Assert.That(effects.Single(item => item.Source == mirrorsOn).End, Is.EqualTo(3).Within(1e-9));
        Assert.That(effects.Single(item => item.Source == filterOff).Duration, Is.Zero);
        Assert.That(effects.Single(item => item.Source == mirrorsOff).Duration, Is.Zero);
    }

    [Test]
    public void DisplayMarkerUsesPauseWhenGroupedWithSetSpeed()
    {
        var source = new JObject();
        var speed = new TimelineEventMarker(1, 17, "SetSpeed", source, true);
        var pause = new TimelineEventMarker(1, 17, "Pause", source, true, 4);

        Assert.That(TimelineEventTracks.DisplayMarker([speed, pause]), Is.EqualTo(pause));
        Assert.That(TimelineEventTracks.DisplayMarker([pause, speed]), Is.EqualTo(pause));
    }

    [Test]
    public void DisplayMarkerKeepsPointGroupsInstantaneous()
    {
        var source = new JObject();
        var first = new TimelineEventMarker(1, 17, "SetSpeed", source, true);
        var second = new TimelineEventMarker(1.05, 18, "Twirl", source, true);

        Assert.That(TimelineEventTracks.DisplayMarker([first, second]), Is.EqualTo(first));
    }

    [TestCase(2, 0, 2, 1, 1)]
    [TestCase(2, 0, 3, 0, 2)]
    [TestCase(2, .5, 2.25, 1, 1)]
    [TestCase(5, 0, 3, 0, 1)]
    [TestCase(5, 0, 5.08, 1, 1)]
    [TestCase(5, .5, 5.25, 1, 1)]
    [NonParallelizable]
    public unsafe void ClickPrefersShortEventsUnderABar(double shortStart, double shortDuration, double clickTime,
        int firstExpected, int expectedCount)
    {
        var source = new JObject();
        var track = new TimelineEventTrack("TimelineTimingEvents", uint.MaxValue,
            [new(2, 0, "Pause", source, true, 6), new(shortStart, 1, "SetSpeed", source, true, shortDuration)]);
        TimelineEventTrack[] tracks = [track];
        var timeline = new Timeline { TrackCount = 2, ViewLength = 10 };
        var signatures = EditorTimeSignatures.Read(null);
        var clock = new EditorBeatClock([0, 1], 120, signatures);
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io->DisplaySize = WidgetDraw.V2(640, 360);
            io->DeltaTime = 1f / 60;
            io->BackendFlags |= (int)ImGuiBackendFlags.ImGuiBackendFlags_RendererHasTextures;

            var target = Frame();
            ImGuiIO.AddMousePosEvent(io, target.x, target.y);
            Frame();
            ImGuiIO.AddMouseButtonEvent(io, 0, 1);
            Frame();

            var picked = timeline.PickedEventGroup;
            Assert.That(picked.HasValue, Is.True);
            Assert.That(picked!.Value.Count, Is.EqualTo(expectedCount));
            Assert.That(picked.Value.At(0), Is.EqualTo(firstExpected));
        }
        finally
        {
            ImGui.DestroyContext(context);
        }

        ImVec2 Frame()
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(WidgetDraw.V2(20, 20), (int)ImGuiCond.ImGuiCond_Always, default);
            ImGui.SetNextWindowSize(WidgetDraw.V2(540, 200), (int)ImGuiCond.ImGuiCond_Always);
            bool open = true;
            ImGui.Begin("Timeline hit test", ref open, (int)ImGuiWindowFlags.ImGuiWindowFlags_NoSavedSettings);
            var origin = ImGui.GetCursorScreenPos();
            float width = ImGui.GetContentRegionAvail().x;
            float gutter = Timeline.LaneLabelWidth(tracks, width);
            var target = WidgetDraw.V2(origin.x + gutter + (float)(clickTime / timeline.ViewLength) * (width - gutter),
                origin.y + timeline.RulerHeight + timeline.TrackHeight * 1.5f);
            timeline.DrawChart("events", 10, clock, signatures, [0, 1], tracks, -1, null,
                true, true, false, 0, null, out _, out _);
            ImGui.End();
            ImGui.EndFrame();
            return target;
        }
    }

    [Test]
    public void FirstIntersectingIncludesAStartedSpanBeforeTheViewport()
    {
        var source = new JObject();
        var markers = new[]
        {
            new TimelineEventMarker(0, 0, "Bloom", source, true, 4),
            new TimelineEventMarker(5, 1, "Flash", source, true),
        };
        Assert.That(TimelineEventTracks.FirstIntersecting(markers, 2), Is.Zero);
        Assert.That(TimelineEventTracks.FirstIntersecting(markers, 4), Is.EqualTo(1));
    }
}
