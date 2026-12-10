using ImGui4NET;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OpenTK.Mathematics;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;
using SharpFAI.Editor.Widgets;
using SharpFAI.Framework;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Serialization;

namespace SharpFAI.Editor.Tests;

public sealed class CameraCurveTests
{
    [TestCase(EventEnums.CamMovementType.Player)]
    [TestCase(EventEnums.CamMovementType.Global)]
    public void CurvesMatchPlaybackAcrossOffsetsEasingAndInterruptedChannels(EventEnums.CamMovementType mode)
    {
        var first = JObject.Parse("""{"floor":0,"eventType":"MoveCamera","angleOffset":90,"position":[8,6],"rotation":30,"zoom":160,"duration":4,"ease":"InQuad"}""");
        var second = JObject.Parse("""{"floor":1,"eventType":"MoveCamera","position":[2,null],"rotation":90,"duration":0,"disabled":{"rotation":true}}""");
        var ignored = JObject.Parse("""{"floor":2,"eventType":"MoveCamera","position":[99,99],"minVfxOnly":true}""");
        var (camera, curves) = Build([first, second, ignored], mode);

        foreach (double time in new[] { 0, .125, .25, .75, .99999, 1, 1.25, 2.25, 3 })
        {
            var sample = camera.Evaluate(time, Vector2.Zero, 100);
            Assert.That(curves.Tracks[0].At(time), Is.EqualTo(sample.Position.X / 2).Within(1e-4));
            Assert.That(curves.Tracks[1].At(time), Is.EqualTo(sample.Position.Y / 2).Within(1e-4));
            Assert.That(curves.Tracks[2].At(time), Is.EqualTo(sample.Rotation).Within(1e-4));
            Assert.That(curves.Tracks[3].At(time), Is.EqualTo(sample.Zoom ?? 100).Within(1e-4));
        }
        Assert.That(curves.Tracks[0].Keys.Single(key => ReferenceEquals(key.Source, first)).Truncated, Is.True);
        Assert.That(curves.Tracks[1].Keys.Single().Truncated, Is.False);
        Assert.That(curves.Tracks[2].Keys.Single().Source, Is.SameAs(first));
        Assert.That(curves.Tracks[0].Keys.Single(key => ReferenceEquals(key.Source, first)).End, Is.EqualTo(2.25));
    }

    [Test]
    public void CameraCurveModesBreakPositionAndKeepRepeatCopiesOutOfTheEditor()
    {
        var first = JObject.Parse("""{"floor":0,"eventType":"MoveCamera","position":[3,4],"eventTag":"cam"}""");
        var repeat = JObject.Parse("""{"floor":0,"eventType":"RepeatEvents","repeatType":"Floor","floorCount":1,"gapLength":1,"tag":"cam"}""");
        var tile = JObject.Parse("""{"floor":2,"eventType":"MoveCamera","relativeTo":"Tile","position":[5,2]}""");
        var (_, curves) = Build([first, repeat, tile], EventEnums.CamMovementType.Global);
        Assert.That(curves.HasRepeats, Is.True);
        Assert.That(curves.Modes.Select(span => span.Mode), Is.EqualTo(new[]
            { EventEnums.CamMovementType.Global, EventEnums.CamMovementType.Tile }));
        Assert.That(curves.Tracks[0].Sections.Single(section => section.Break).Start, Is.EqualTo(2));
        Assert.That(curves.Tracks[0].At(2), Is.EqualTo(5));
        Assert.That(curves.Tracks[0].Keys.Select(key => key.Source), Is.EqualTo(new[] { first, tile }));
    }

    [Test]
    public void DurationEditsRestoreTheDisabledFlagAcrossUndoAndRedo()
    {
        var document = new EditorDocument();
        var source = JObject.Parse("""{"floor":0,"eventType":"MoveCamera","duration":5,"disabled":{"duration":true,"zoom":true}}""");
        Assert.That(document.Add(source, decoration: false), Is.True);
        var group = new object();
        document.SetEnabledEventField(source, "duration", new JValue(2d), group);
        document.SetEnabledEventField(source, "duration", new JValue(3d), group);
        document.Undo();
        Assert.That((double?)source["duration"], Is.EqualTo(5));
        Assert.That((bool?)source["disabled"]?["duration"], Is.True);
        document.Redo();
        Assert.That((double?)source["duration"], Is.EqualTo(3));
        Assert.That(source["disabled"]?["duration"], Is.Null);
        Assert.That((bool?)source["disabled"]?["zoom"], Is.True);
    }

    [TestCase(false), TestCase(true), NonParallelizable]
    public unsafe void ToggleAndDragCameraTargetThroughTheTimeline(bool horizontal)
    {
        var document = new EditorDocument();
        var source = JObject.Parse("""{"floor":0,"eventType":"MoveCamera","duration":2,"position":[4,2]}""");
        Assert.That(document.Add(source, decoration: false), Is.True);
        var (_, model) = Build([source], EventEnums.CamMovementType.Global);
        var timeline = new Timeline
        {
            TrackCount = 2, ViewLength = 6, Playhead = .5, CameraCurvesReady = true, CurveModel = model, CurveDocument = document,
        };
        TimelineEventTrack[] events = [new("TimelineCameraEvents", uint.MaxValue, [])];
        var signatures = EditorTimeSignatures.Read(null);
        var clock = new EditorBeatClock([0, 1, 2], 120, signatures);
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io->DisplaySize = WidgetDraw.V2(820, 650);
            io->DeltaTime = 1f / 60;
            io->BackendFlags |= (int)ImGuiBackendFlags.ImGuiBackendFlags_RendererHasTextures;

            var (toggle, target) = Frame();
            Move(toggle);
            Button(1);
            Button(0);
            Assert.That(timeline.CameraCurvesExpanded, Is.True);
            Assert.That(timeline.Playhead, Is.EqualTo(.5));
            Move(target);
            Button(1);
            Assert.That(timeline.PickedCameraEvent, Is.SameAs(source));
            Move(WidgetDraw.V2(target.x + (horizontal ? 12 : 0), target.y - (horizontal ? 0 : 12)));
            Move(WidgetDraw.V2(target.x + (horizontal ? 24 : 0), target.y - (horizontal ? 0 : 24)));
            Button(0);
            if (horizontal)
            {
                Assert.That((double?)source["duration"], Is.GreaterThan(2));
                Assert.That((double?)source["position"]?[0], Is.EqualTo(4));
            }
            else
            {
                Assert.That((double?)source["position"]?[0], Is.GreaterThan(4));
                Assert.That((double?)source["duration"], Is.EqualTo(2));
            }
            Assert.That((double?)source["position"]?[1], Is.EqualTo(2));
            document.Undo();
            Assert.That((double?)source["position"]?[0], Is.EqualTo(4));
            Assert.That((double?)source["duration"], Is.EqualTo(2));
            Move(toggle);
            Button(1);
            Assert.That(timeline.CameraCurvesExpanded, Is.False);

            void Move(ImVec2 point) { ImGuiIO.AddMousePosEvent(io, point.x, point.y); Frame(); }
            void Button(byte down) { ImGuiIO.AddMouseButtonEvent(io, 0, down); Frame(); }
        }
        finally { ImGui.DestroyContext(context); }

        (ImVec2 Toggle, ImVec2 Target) Frame()
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(WidgetDraw.V2(20, 20), (int)ImGuiCond.ImGuiCond_Always, default);
            ImGui.SetNextWindowSize(WidgetDraw.V2(720, 400), (int)ImGuiCond.ImGuiCond_Always);
            bool open = true;
            ImGui.Begin("Camera curve test", ref open, (int)ImGuiWindowFlags.ImGuiWindowFlags_NoSavedSettings);
            var origin = ImGui.GetCursorScreenPos();
            float width = ImGui.GetContentRegionAvail().x;
            float gutter = Timeline.LaneLabelWidth(events, width);
            float row = origin.y + timeline.RulerHeight + timeline.TrackHeight;
            float labelEnd = origin.x + 8 + ImGui.CalcTextSize(L.T("TimelineCameraEvents")).x;
            var toggle = WidgetDraw.V2(Math.Min(labelEnd + 13, origin.x + gutter - 9), row + timeline.TrackHeight * .5f);
            var target = WidgetDraw.V2(origin.x + gutter + (width - gutter) / 6, row + timeline.TrackHeight + 18 + 8);
            timeline.DrawChart("curves", 6, clock, signatures, [0, 1, 2], events, -1, null,
                true, true, false, .5, null, out _, out _);
            ImGui.End();
            ImGui.EndFrame();
            return (toggle, target);
        }
    }

    private static (CameraTimeline Camera, CameraCurves Curves) Build(JObject[] actions, EventEnums.CamMovementType mode)
    {
        var document = new EditorDocument();
        var level = document.SnapshotForPlayback();
        foreach (var action in actions) level.actions.Add(action.DeepClone());
        var events = PlaybackEventBinder.BindForEditor(level);
        Floor[] floors = [new(0, 180, default), new(0, 180, default), new(0, 180, default)];
        var time = new LevelRenderer.PlaybackTimeline { EntryTimes = [0, 1, 2], FloorBpms = [120, 120, 120] };
        var settings = new LevelPlaybackSettings { CameraRelativeTo = mode, CameraZoom = 100 };
        var camera = CameraTimeline.Build(events, floors, time, settings, 2, playerAt: _ => Vector2.Zero)!;
        return (camera, new CameraCurves(camera.CaptureCurves(), actions, time.FloorBpms));
    }
}
