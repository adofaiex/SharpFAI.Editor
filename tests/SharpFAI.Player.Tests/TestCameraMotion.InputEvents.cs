using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpFAI.Player.Engine;

namespace SharpFAI.Player.Tests;

public partial class TestCameraMotion
{
    [TestCase(false), TestCase(true)]
    public void InputEventsReceiveSpaceDownAndUpInAutomaticAndManualPlayback(bool manual)
    {
        using var renderer = CreatePlayback(
            """{"floor":0,"eventType":"SetInputEvent","target":"Confirm","state":"Down","targetEventTag":"press"}""",
            """{"floor":0,"eventType":"SetInputEvent","target":"Confirm","state":"Up","targetEventTag":"release"}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"extra press","zoom":300}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"release","rotation":60}""");
        var camera = Get<CameraTimeline>(renderer, "_cameraTimeline");
        renderer.SetManualPlay(manual);
        renderer.Play();
        Assert.That(camera.Triggers.Active, Is.Empty, "Input-bound effects must wait for real input.");
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(renderer.IsPlaying, Is.True);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(1));
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(1), "Key auto-repeat must not duplicate input effects.");
        renderer.HandleInputEvent(Keys.Space, false);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(2));
        Assert.That(camera.Evaluate(0, 150).Zoom, Is.EqualTo(300));
        Assert.That(camera.Evaluate(0, 150).Rotation, Is.EqualTo(60));
        renderer.Pause();
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(2), "Paused views must not receive new input effects.");
        renderer.Restart();
        Assert.That(camera.Triggers.Active, Is.Empty, "Restart must remove effects caused by the previous attempt.");
    }

    [Test]
    public void InputBindingsFollowTheirActivationTimeAndReplaceOnlyTheSameTargetAndState()
    {
        using var renderer = CreatePlayback(
            """{"floor":0,"eventType":"SetInputEvent","target":"Any","state":"Up","targetEventTag":"release"}""",
            """{"floor":0,"eventType":"SetInputEvent","target":"Confirm","state":"Down","targetEventTag":"first","ignoreInput":true}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"first","zoom":300,"angleOffset":90}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"release","rotation":60}""",
            """{"floor":1,"eventType":"SetInputEvent","target":"Confirm","state":"Down","targetEventTag":"second","angleOffset":90}""",
            """{"floor":1,"eventType":"MoveCamera","eventTag":"second","zoom":200}""",
            """{"floor":2,"eventType":"SetInputEvent","target":"Confirm","state":"Down","targetEventTag":"NONE"}""");
        var camera = Get<CameraTimeline>(renderer, "_cameraTimeline");
        var times = Get<double[]>(renderer, "_entryTimes");
        renderer.Play();
        Assert.That(renderer.HandleInputEvent(Keys.Space, true), Is.True, "ignoreInput must consume the gameplay hit.");
        Assert.That(camera.Evaluate(.24, 150).Zoom, Is.Null);
        Assert.That(camera.Evaluate(.25, 150).Zoom, Is.EqualTo(300), "Target angle offsets are relative to real input time.");
        Assert.That(renderer.HandleInputEvent(Keys.Space, false), Is.False);
        Assert.That(camera.Evaluate(.25, 150).Rotation, Is.EqualTo(60));

        double secondBinding = times[1] + .3;
        renderer.Seek(secondBinding);
        renderer.Play();
        Assert.That(camera.Triggers.Active, Is.Empty, "Seeking must clear previous input effects.");
        Assert.That(renderer.HandleInputEvent(Keys.Space, true), Is.False);
        renderer.HandleInputEvent(Keys.Space, false);
        Assert.That(camera.Evaluate(secondBinding, 150).Zoom, Is.EqualTo(200));
        Assert.That(camera.Evaluate(secondBinding, 150).Rotation, Is.EqualTo(60), "The Up binding persists across a Down replacement.");
        renderer.Seek(times[2] + .1);
        renderer.Play();
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(camera.Triggers.Active, Is.Empty, "NONE clears a binding without activating its old target.");
    }

    [Test]
    public void CancelingOneTouchDoesNotReleaseOtherTouchesOrPhysicalKeys()
    {
        using var renderer = CreatePlayback(
            """{"floor":0,"eventType":"SetInputEvent","target":"Any","state":"Up","targetEventTag":"release"}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"release","rotation":60}""");
        var camera = Get<CameraTimeline>(renderer, "_cameraTimeline");
        renderer.Play();
        renderer.HandleInputEvent(Keys.A, true);
        renderer.HandleTouchInputEvent(1, true);
        renderer.HandleTouchInputEvent(2, true);
        renderer.CancelTouchInputEvent(1);
        renderer.HandleTouchInputEvent(1, false);
        Assert.That(camera.Triggers.Active, Is.Empty);
        renderer.HandleTouchInputEvent(2, false);
        renderer.HandleInputEvent(Keys.A, false);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(2));
    }

    [TestCase(Keys.A, "Action1")]
    [TestCase(Keys.J, "Action2")]
    [TestCase(Keys.Space, "Confirm")]
    [TestCase(Keys.Enter, "Confirm")]
    [TestCase(Keys.Up, "Up")]
    [TestCase(Keys.Down, "Down")]
    [TestCase(Keys.Left, "Left")]
    [TestCase(Keys.Right, "Right")]
    public void InputTargetMappingTriggersOnlyMatchingBindings(Keys key, string target)
    {
        using var renderer = CreatePlayback(
            $$"""{"floor":0,"eventType":"SetInputEvent","target":"{{target}}","state":"Down","targetEventTag":"input"}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"input","rotation":60}""");
        var camera = Get<CameraTimeline>(renderer, "_cameraTimeline");
        renderer.Play();
        renderer.HandleInputEvent(Keys.F12, true);
        Assert.That(camera.Triggers.Active, Is.Empty);
        renderer.HandleInputEvent(key, true);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(1));
    }

    [Test]
    public void InputBindingsCoverTrackSceneBackdropAndCameraWithoutRequiringDecorations()
    {
        using var renderer = CreatePlayback(
            """{"floor":0,"eventType":"SetInputEvent","target":"Any","state":"Down","targetEventTag":"input"}""",
            """{"floor":0,"eventType":"MoveCamera","eventTag":"input","zoom":300}""",
            """{"floor":0,"eventType":"ScalePlanets","eventTag":"input","targetPlanet":"All","scale":200}""",
            """{"floor":0,"eventType":"Flash","eventTag":"input","plane":"Foreground","startOpacity":90,"endOpacity":90}""",
            """{"floor":0,"eventType":"MoveTrack","eventTag":"input","positionOffset":[2,0]}""",
            """{"floor":0,"eventType":"RepeatEvents","tag":"input","repetitions":2,"interval":1}""");
        var camera = Get<CameraTimeline>(renderer, "_cameraTimeline");
        var scene = Get<SceneEffectTimeline>(renderer, "_sceneEffects");
        var backdrop = Get<BackdropTimeline>(renderer, "_backdrop");
        var track = Get<RuntimeTrackTimeline>(renderer, "_trackRuntime");
        renderer.Play();
        Assert.That(camera.Triggers.Authored, Has.Length.EqualTo(1), "Input-bound effects do not create timed repeats.");
        Assert.That(camera.Triggers.Active, Is.Empty);
        Assert.That(scene.Triggers.Active, Is.Empty);
        renderer.HandleInputEvent(Keys.Space, true);
        Assert.That(camera.Triggers.Active, Has.Count.EqualTo(1));
        Assert.That(scene.Triggers.Active, Has.Count.EqualTo(1));
        Assert.That(backdrop.Triggers.Active, Has.Count.EqualTo(1));
        Assert.That(track.Triggers.Active, Has.Count.EqualTo(1));
    }

}
