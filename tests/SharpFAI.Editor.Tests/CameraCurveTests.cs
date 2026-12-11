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

    [Test, Combinatorial]
    public void CreatingAKeyOnAnOccupiedFloorOnlyChangesItsChannel(
        [Values(0, 1, 2, 3)] int channelIndex, [Values] EventEnums.CamMovementType mode, [Values] bool legacy)
    {
        var channel = (CameraCurveChannel)channelIndex;
        var document = new EditorDocument();
        var existing = JObject.Parse("""
            {"floor":0,"eventType":"MoveCamera","angleOffset":180,"duration":4,
             "position":[6,8],"rotation":40,"zoom":160}
            """);
        var sameFloor = JObject.Parse("""{"floor":1,"eventType":"MoveCamera","angleOffset":720,"zoom":120}""");
        document.Add(existing, decoration: false);
        document.Add(sameFloor, decoration: false);
        Floor[] floors = [new(0, 180, new(2, 3)), new(0, 180, new(10, -12)), new(0, 180, new(30, 20))];
        var settings = new LevelPlaybackSettings
        {
            CameraRelativeTo = mode, CameraZoom = 100, LegacyCameraRelativeTo = legacy,
        };
        var (before, curves) = Build([existing, sameFloor], mode, settings, floors);
        var source = curves.CreateEvent(1, 1, channel, new(10, -12), legacy)!;
        Assert.That(document.Add(source, decoration: false), Is.True);
        Assert.That(document.Events(1), Is.EqualTo(new[] { sameFloor, source }));
        Assert.That(source["relativeTo"], Is.Null);
        if (channel is CameraCurveChannel.X or CameraCurveChannel.Y)
            Assert.That(source["position"]![1 - channelIndex]!.Type, Is.EqualTo(JTokenType.Null));
        var added = Build([existing, sameFloor, source], mode, settings, floors).Curves;
        var addedKey = added.Tracks[channelIndex].Keys.Single(key => ReferenceEquals(key.Source, source));
        Assert.That(Timeline.PrepareCameraDurationEdit(document, addedKey), Is.Null);

        document.SetEnabledEventField(source, "duration", new JValue(3), null);
        document.SetEnabledEventField(source, "ease", new JValue("InQuad"), null);
        var saved = JArray.Parse(document.SnapshotForPlayback().actions.ToString()).OfType<JObject>().ToArray();
        var (after, changed) = Build(saved, mode, settings, floors);
        Assert.That(changed.Modes, Is.EqualTo(curves.Modes));
        var newKey = changed.Tracks[channelIndex].Keys.Single(key => ReferenceEquals(key.Source, saved[2]));
        Assert.That(newKey.End, Is.EqualTo(2.5));
        Assert.That(newKey.Timing.Ease, Is.EqualTo(EventEnums.Ease.InQuad));
        Assert.That(changed.Tracks.Where(track => track.Channel != channel)
            .SelectMany(track => track.Keys).Any(key => ReferenceEquals(key.Source, saved[2])), Is.False);
        foreach (double time in new[] { .75, 1.25, 1.75, 2.5 })
        {
            var oldPose = before.Evaluate(time, Vector2.Zero, 100);
            var newPose = after.Evaluate(time, Vector2.Zero, 100);
            if (channel != CameraCurveChannel.X) Assert.That(newPose.Position.X, Is.EqualTo(oldPose.Position.X));
            if (channel != CameraCurveChannel.Y) Assert.That(newPose.Position.Y, Is.EqualTo(oldPose.Position.Y));
            if (channel != CameraCurveChannel.Rotation) Assert.That(newPose.Rotation, Is.EqualTo(oldPose.Rotation));
            if (channel != CameraCurveChannel.Zoom) Assert.That(newPose.Zoom, Is.EqualTo(oldPose.Zoom));
            foreach (var track in changed.Tracks.Where(track => track.Channel != channel))
                Assert.That(track.At(time), Is.EqualTo(curves.Tracks[(int)track.Channel].At(time)));
        }
        Assert.That(Value(after.Evaluate(2.5, Vector2.Zero, 100)),
            Is.EqualTo(Value(before.Evaluate(1, Vector2.Zero, 100))).Within(1e-4));

        float? Value(CameraTimeline.Sample pose) => channel switch
        {
            CameraCurveChannel.X => pose.Position.X,
            CameraCurveChannel.Y => pose.Position.Y,
            CameraCurveChannel.Rotation => pose.Rotation,
            _ => pose.Zoom,
        };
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

    [TestCase(false, false), TestCase(true, false), TestCase(true, true), NonParallelizable]
    public unsafe void ToggleAndDragCameraTargetThroughTheTimeline(bool horizontal, bool cancel)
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
            if (cancel)
            {
                Move(target);
                Assert.That(document.ActionTokens.Count(), Is.EqualTo(1));
                Move(WidgetDraw.V2(target.x + 30, target.y));
                Assert.That(document.ActionTokens.Count(), Is.EqualTo(2));
                ImGuiIO.AddKeyEvent(io, ImGuiKey.ImGuiKey_Escape, 1);
                ImGui.NewFrame();
                Assert.That(timeline.HandleCameraCurveKeys(true), Is.True);
                ImGui.EndFrame();
                ImGuiIO.AddKeyEvent(io, ImGuiKey.ImGuiKey_Escape, 0);
                Button(0);
                Assert.That(document.ActionTokens.Count(), Is.EqualTo(1));
                Assert.That(JToken.DeepEquals(source, JObject.Parse("""{"floor":0,"eventType":"MoveCamera","duration":2,"position":[4,2]}""")), Is.True);
                return;
            }
            Button(0);
            if (horizontal)
            {
                var independent = document.ActionTokens.OfType<JObject>().Last();
                Assert.That((double?)independent["duration"], Is.GreaterThan(2));
                Assert.That((double?)independent["position"]?[0], Is.EqualTo(4));
                Assert.That(independent["position"]?[1]!.Type, Is.EqualTo(JTokenType.Null));
                Assert.That((double?)source["duration"], Is.EqualTo(2));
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
            Assert.That(document.ActionTokens.Count(), Is.EqualTo(1));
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

    [Test, Combinatorial]
    public void MovingOneChannelPreservesOtherPlaybackChannelsAndUndoesTheSplit(
        [Values(0, 1, 2, 3)] int channelIndex, [Values] EventEnums.CamMovementType mode,
        [Values(false, true)] bool legacy, [Values(false, true)] bool explicitMode)
    {
        var channel = (CameraCurveChannel)channelIndex;
        var document = new EditorDocument();
        document.Set(document.Settings, "relativeTo", "Global");
        document.Set(document.Settings, "legacyCamRelativeTo", legacy);
        var initial = JObject.Parse("""{"floor":0,"eventType":"MoveCamera","position":[1,2],"rotation":10,"zoom":120}""");
        var source = JObject.Parse("""{"floor":1,"eventType":"MoveCamera","position":[4,6],"rotation":30,"zoom":160,"duration":2,"ease":"InQuad"}""");
        if (explicitMode) source["relativeTo"] = mode.ToString();
        document.Add(initial, decoration: false);
        document.Add(source, decoration: false);
        var original = (JObject)source.DeepClone();
        var settings = new LevelPlaybackSettings
        {
            CameraRelativeTo = explicitMode ? EventEnums.CamMovementType.Global : mode,
            CameraZoom = 100, LegacyCameraRelativeTo = legacy,
        };
        var (before, curves) = Build([initial, source], settings.CameraRelativeTo, settings);
        var key = curves.Tracks[(int)channel].Keys.Single(key => ReferenceEquals(key.Source, source));
        var edit = Timeline.PrepareCameraDurationEdit(document, key)!;
        var group = new object();
        document.SetCameraChannelDuration(edit, 3, group);
        document.SetCameraChannelDuration(edit, 4, group);
        var (after, changed) = Build(document.ActionTokens.OfType<JObject>().ToArray(), settings.CameraRelativeTo, settings);
        Assert.That(changed.Tracks[(int)channel].Keys.Last().End, Is.EqualTo(3));
        var independentKey = changed.Tracks[(int)channel].Keys.Single(key => ReferenceEquals(key.Source, edit.Channel));
        Assert.That(Timeline.PrepareCameraDurationEdit(document, independentKey), Is.Null);
        Assert.That(changed.Tracks[(int)channel].At(4), Is.EqualTo(curves.Tracks[(int)channel].At(4)).Within(1e-4));
        foreach (double time in new[] { .5, 1, 1.25, 1.5, 2, 2.5, 3, 4 })
        {
            var oldPose = before.Evaluate(time, Vector2.Zero, 100);
            var newPose = after.Evaluate(time, Vector2.Zero, 100);
            if (channel != CameraCurveChannel.X) Assert.That(newPose.Position.X, Is.EqualTo(oldPose.Position.X).Within(1e-4));
            if (channel != CameraCurveChannel.Y) Assert.That(newPose.Position.Y, Is.EqualTo(oldPose.Position.Y).Within(1e-4));
            if (channel != CameraCurveChannel.Rotation) Assert.That(newPose.Rotation, Is.EqualTo(oldPose.Rotation).Within(1e-4));
            if (channel != CameraCurveChannel.Zoom) Assert.That(newPose.Zoom, Is.EqualTo(oldPose.Zoom).Within(1e-4));
        }
        var savedActions = JArray.Parse(document.SnapshotForPlayback().actions.ToString()).OfType<JObject>().ToArray();
        var (reopened, _) = Build(savedActions, settings.CameraRelativeTo, settings);
        Assert.That(reopened.Evaluate(1.5, Vector2.Zero, 100), Is.EqualTo(after.Evaluate(1.5, Vector2.Zero, 100)));
        document.Undo();
        Assert.That(JToken.DeepEquals(source, original), Is.True);
        Assert.That(document.ActionTokens.Count(), Is.EqualTo(2));
        document.Redo();
        Assert.That(document.ActionTokens.Count(), Is.EqualTo(3));
        document.CancelEditGroup(group);
        Assert.That(JToken.DeepEquals(source, original), Is.True);
        Assert.That(document.ActionTokens.Count(), Is.EqualTo(2));
    }

    private static (CameraTimeline Camera, CameraCurves Curves) Build(JObject[] actions, EventEnums.CamMovementType mode,
        LevelPlaybackSettings? playbackSettings = null, Floor[]? floors = null)
    {
        var document = new EditorDocument();
        var level = document.SnapshotForPlayback();
        foreach (var action in actions) level.actions.Add(action.DeepClone());
        var events = PlaybackEventBinder.BindForEditor(level);
        floors ??= [new(0, 180, default), new(0, 180, default), new(0, 180, default)];
        var time = new LevelRenderer.PlaybackTimeline { EntryTimes = [0, 1, 2], FloorBpms = [120, 120, 120] };
        var settings = playbackSettings ?? new LevelPlaybackSettings { CameraRelativeTo = mode, CameraZoom = 100 };
        var camera = CameraTimeline.Build(events, floors, time, settings, 2, playerAt: _ => Vector2.Zero)!;
        return (camera, new CameraCurves(camera.CaptureCurves(), actions, time.FloorBpms));
    }
}
