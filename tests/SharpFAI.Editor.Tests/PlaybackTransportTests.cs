using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using ImGui4NET;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpFAI.Editor.Canvas;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Mods;
using SharpFAI.ModApi;
using SharpFAI.Player;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Player.Engine.Play;
using SharpFAI.Util;
using Thrust.Audio;

namespace SharpFAI.Editor.Tests;

public sealed class PlaybackTransportTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCase(50)]
    [TestCase(100)]
    [TestCase(150)]
    public void ManualStartSkipsMusicIntroAndKeepsFirstHitOnTheSongClock(int pitch)
    {
        var document = new EditorDocument();
        document.Settings["bpm"] = 320;
        document.Settings["pitch"] = pitch;
        document.Settings["offset"] = 9500;
        document.Settings["countdownTicks"] = 4;
        document.Settings["separateCountdownTime"] = true;
        using var renderer = PrepareRenderer(document, out var timing);
        renderer.EnableAudioOutput = false;
        renderer.Play();
        Assert.That(renderer.PlayTime, Is.Zero);
        renderer.Pause();
        renderer.SelectFloor(0);
        renderer.SetManualPlay(true);
        Assert.That(renderer.PlayTime, Is.EqualTo(8.75).Within(1e-8));
        Assert.That(renderer.PlaySession.Countdown, Is.EqualTo(3));
        Assert.That(timing.EntryTimes[1], Is.EqualTo(9.5).Within(1e-8));
        double firstPress = .75 / timing.Pitch;
        renderer.Tick(firstPress / 2);
        Assert.That(renderer.PlaySession.Countdown, Is.EqualTo(1));
        renderer.PlayInput.Push(Keys.A, true, firstPress);
        renderer.Tick(firstPress);
        Assert.That(renderer.PlaySession.GetResult(1), Is.EqualTo(HitMargin.Perfect));
        renderer.ResetManualPlay();
        Assert.That(renderer.PlayTime, Is.EqualTo(8.75).Within(1e-8));
        Assert.That(renderer.PlaySession.Countdown, Is.EqualTo(3));
        renderer.Seek(1.25);
        Assert.That(renderer.PlayTime, Is.EqualTo(1.25));
        Assert.That(renderer.PlaySession.Countdown, Is.Null);
    }

    [Test]
    public async Task AutoTapUsesTheManualClockAcrossStallsPauseSeekAndRetry()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        await using var host = new ModHost(UiHost.Editor, root.Path);
        const string id = "com.sharpfai.auto-tap";
        await host.InitializeAsync();
        await host.InstallAsync(Path.Combine(TestContext.CurrentContext.TestDirectory, "ModFixtures", "SharpFAI.AutoTap.sharpfaimod"));
        await host.EnableAsync(id);
        Assert.That(host.Entries<ManualInputProvider>(UiHost.Editor), Has.Count.EqualTo(1));
        Assert.That(host.Entries<ManualInputProvider>(UiHost.Export), Is.Empty);
        var path = Environment.GetEnvironmentVariable("SHARPFAI_BURST_CHART");
        var document = new EditorDocument(path);
        if (path == null)
        {
            document.InsertTiles(0, new double[40]);
            document.Add(new JObject { ["floor"] = 2, ["eventType"] = "Multitap", ["taps"] = 3 }, false);
            document.Add(new JObject { ["floor"] = 3, ["eventType"] = "Hold", ["duration"] = 2 }, false);
        }
        using var renderer = PrepareRenderer(document, out var timing);
        renderer.EnableAudioOutput = false;
        renderer.Mods = host;
        renderer.ModTarget = UiHost.Editor;
        renderer.SetManualPlay(true);
        var session = renderer.PlaySession;
        double now = 0;
        double start = session.Time;
        renderer.Tick(now += 1.15);
        Assert.That(session.Time, Is.EqualTo(start + 1.15 * timing.Pitch).Within(.00001));
        renderer.Pause();
        double frozen = session.Time;
        renderer.Tick(now += .3);
        Assert.That(session.Time, Is.EqualTo(frozen));
        renderer.Play();
        int frame = 0;
        while (renderer.IsPlaying && now < timing.EntryTimes[^1] / timing.Pitch + 10)
        {
            double delta = ++frame % 347 == 0 ? .27 : 1d / 60;
            renderer.Tick(now += delta);
        }
        TestContext.Out.WriteLine($"AutoTap: floor={session.CurrentFloor}/{renderer.FloorCount - 1}, total={session.Stats.Total}, perfect={session.Stats[HitMargin.Perfect]}, last={session.LastHit}");
        Assert.That(session.Failed, Is.False, session.LastHit.ToString());
        Assert.That(session.Completed, Is.True);
        Assert.That(session.Stats[HitMargin.Perfect], Is.EqualTo(renderer.FloorCount - 1));
        renderer.Restart();
        renderer.Play();
        renderer.Tick(now += (timing.EntryTimes[1] - session.Time) / timing.Pitch + .001);
        Assert.That(session.GetResult(1), Is.EqualTo(HitMargin.Perfect));
        renderer.Seek(timing.EntryTimes[6]);
        renderer.Tick(now += (timing.EntryTimes[7] - timing.EntryTimes[6]) / timing.Pitch + .001);
        Assert.That(session.GetResult(7), Is.EqualTo(HitMargin.Perfect));
        await host.DisableAsync(id);
        renderer.Restart();
        renderer.Play();
        renderer.Tick(now += (timing.EntryTimes[1] - session.Time) / timing.Pitch + .001);
        Assert.That(session.GetResult(1), Is.Null);
    }

    [Test, Explicit("Uses OpenAL Soft with ALSOFT_DRIVERS=null.")]
    public void ManualClockRecoversPlayedSamplesAfterMixedAudioUnderrun()
    {
        Assert.That(AudioEngine.Initialize(), Is.True);
        try
        {
            var document = new EditorDocument();
            document.InsertTiles(0, new double[16]);
            using var renderer = PrepareRenderer(document, out _);
            renderer.EnableAudioOutput = false;
            Set(renderer, "_audioMusic", new DecodedAudio { Pcm = new byte[48000 * 16], Channels = 1, SampleRate = 48000 });
            Set(renderer, "_audioBackendReady", true);
            renderer.SetManualPlay(true);
            renderer.PlaySession.NoFail = true;
            double start = renderer.PlayTime;
            var clock = Stopwatch.StartNew();
            while (renderer.PlayTime == start && clock.Elapsed.TotalSeconds < 3)
            {
                renderer.Tick(clock.Elapsed.TotalSeconds);
                Thread.Sleep(3);
            }
            Assert.That(renderer.PlayTime, Is.GreaterThan(start));
            var stream = (SharpFAI.Player.ModSupport.RealtimeModAudioStream)typeof(LevelRenderer)
                .GetField("_modAudio", PrivateInstance)!.GetValue(renderer)!;
            if (OperatingSystem.IsWindows())
            {
                double prior = renderer.PlayTime;
                Thread.Sleep(350);
                Assert.That(stream.TryGetPosition(out double position), Is.True);
                renderer.Tick(clock.Elapsed.TotalSeconds);
                TestContext.Out.WriteLine($"Window stalled 350 ms, audio advanced {(position - prior) * 1000:F1} ms");
                Assert.That(stream.UnderrunPosition, Is.Null);
                Assert.That(position - prior, Is.GreaterThan(.25));
                Assert.That(renderer.PlayTime, Is.EqualTo(position * renderer.PlaybackRate).Within(.06));
                // Stop background servicing to exercise recovery from a genuine underrun too.
                ((Timer)stream.GetType().GetField("_refill", PrivateInstance)!.GetValue(stream)!).Dispose();
            }
            double before = renderer.PlayTime;
            Thread.Sleep(350);
            renderer.Tick(clock.Elapsed.TotalSeconds);
            Assert.That(stream.UnderrunPosition, Is.Not.Null);
            Assert.That(renderer.PlayTime, Is.GreaterThan(before));
            Assert.That(renderer.PlayTime, Is.EqualTo(stream.UnderrunPosition!.Value * renderer.PlaybackRate).Within(.00001));
            Assert.That(renderer.PlayTime - before, Is.LessThan(.25));
        }
        finally { AudioEngine.Shutdown(); }
    }

    [TestCase(4096, .008192)]
    [TestCase(8800, 1.1)]
    public unsafe void ManualBurstKeepsTimedHitsOutOfTheUiQueue(int taps, double duration)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io->IniFilename = null;
            io->DisplaySize = new() { x = 1280, y = 720 };
            io->DeltaTime = 1f / 60;
            io->BackendFlags |= (int)ImGuiBackendFlags.ImGuiBackendFlags_RendererHasTextures;
            ImGui.NewFrame();
            ImGui.EndFrame();
            var document = new EditorDocument(Environment.GetEnvironmentVariable("SHARPFAI_BURST_CHART"));
            if (document.LastFloor < 8) document.InsertTiles(0, new double[8]);
            using var renderer = PrepareRenderer(document, out var timing);
            using var calibration = new AudioCalibrationWindow();
            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_document", document);
            Set(editor, "_settingsWindow", new ApplicationSettingsWindow());
            Set(editor, "_audioCalibration", calibration);
            Set(editor, "_playback", renderer);
            Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults);
            var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
            view.SetValue(editor, Enum.Parse(view.FieldType, "Manual"));
            Set(editor, "_displayedRevision", typeof(EditorWindow).GetProperty("CurrentPlaybackRevision", PrivateInstance)!.GetValue(editor));
            renderer.SetManualPlay(true);
            renderer.PlaySession.NoFail = true;
            renderer.Play();
            renderer.PlaySession.Advance(timing.EntryTimes[1] - .01, 0, 0, [], 1);
            var feed = typeof(EditorWindow).GetMethod("FeedEditorKey", PrivateInstance)!
                .CreateDelegate<Action<OpenTK.Windowing.Common.KeyboardKeyEventArgs, bool, double?>>(editor);
            double interval = duration / taps;
            int before = context->InputEventsQueue.Size;
            var elapsed = Stopwatch.StartNew();
            for (int i = 0; i < taps; i++)
            {
                var args = new OpenTK.Windowing.Common.KeyboardKeyEventArgs(Keys.A + i % 8, 0, 0, false);
                feed(args, true, i * interval);
                feed(args, false, (i + .5) * interval);
            }
            int queued = context->InputEventsQueue.Size - before;
            TestContext.Out.WriteLine($"Floors={renderer.FloorCount}, input={elapsed.Elapsed.TotalMilliseconds:F3}ms, UI events={queued}");
            Assert.That(renderer.PlayInput.PendingCount, Is.EqualTo(taps * 2));
            Assert.That(renderer.PlayInput.Pending[^1].Time, Is.EqualTo(duration - .5 * interval).Within(1e-10));
            renderer.EnableAudioOutput = false;
            Set(renderer, "_playTime", renderer.PlaySession.Time);
            elapsed.Restart();
            renderer.Tick(duration);
            TestContext.Out.WriteLine($"Tick={elapsed.Elapsed.TotalMilliseconds:F3}ms, texts={renderer.PlaySession.HitTexts.Count}");
            Assert.That(renderer.PlayInput.PendingCount, Is.Zero);
            Assert.That(queued, Is.Zero);
            Assert.That(renderer.PlaySession.HitTexts.Count, Is.LessThanOrEqualTo(HitTextBuffer.Capacity));
            Assert.That(renderer.PlaySession.Stats.Total, Is.GreaterThan(HitTextBuffer.Capacity));

            var chord = new OpenTK.Windowing.Common.KeyboardKeyEventArgs(Keys.B, 0, KeyModifiers.Control, false);
            feed(chord, true, duration + .01);
            feed(chord, false, duration + .02);
            Assert.That(context->InputEventsQueue.Size, Is.EqualTo(before));
            io->WantTextInput = 1;
            feed(chord, true, duration + .03);
            io->WantTextInput = 0;
            int afterTyping = context->InputEventsQueue.Size;
            Assert.That(afterTyping, Is.GreaterThan(before));
            feed(chord, false, duration + .04);
            Assert.That(context->InputEventsQueue.Size, Is.GreaterThan(afterTyping));
        }
        finally { ImGui.DestroyContext(context); }
    }

    [TestCase(Keys.LeftShift)]
    [TestCase(Keys.RightShift)]
    [TestCase(Keys.LeftControl)]
    [TestCase(Keys.RightControl)]
    [TestCase(Keys.LeftAlt)]
    [TestCase(Keys.RightAlt)]
    [TestCase(Keys.LeftSuper)]
    [TestCase(Keys.Tab)]
    [TestCase(Keys.F1)]
    public unsafe void ManualPlayRoutesFunctionKeysAndTheirReleases(Keys key)
    {
        var context = ImGui.CreateContext();
        try
        {
            var document = new EditorDocument();
            document.InsertTiles(0, new double[8]);
            using var renderer = PrepareRenderer(document, out _);
            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_document", document);
            Set(editor, "_settingsWindow", new ApplicationSettingsWindow());
            Set(editor, "_playback", renderer);
            Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults);
            Set(editor, "_playbackClock", Stopwatch.StartNew());
            var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
            view.SetValue(editor, Enum.Parse(view.FieldType, "Manual"));
            Set(editor, "_displayedRevision", typeof(EditorWindow).GetProperty("CurrentPlaybackRevision", PrivateInstance)!.GetValue(editor));
            renderer.SetManualPlay(true);
            renderer.Play();
            var args = new OpenTK.Windowing.Common.KeyboardKeyEventArgs(key, 0, 0, false);
            Call(editor, "FeedPlaybackKey", args, true, .123);
            Call(editor, "FeedPlaybackKey", args, false, .127);
            Assert.That(renderer.PlayInput.Pending.ToArray().Select(e => (e.Code, e.Pressed, e.Time)),
                Is.EqualTo(new[] { ((int)key, true, .123), ((int)key, false, .127) }));
        }
        finally { ImGui.DestroyContext(context); }
    }

    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    public void ResumingWithoutATileSelectionKeepsTheExactPlayhead(bool manual, bool shortcut, bool configuredSpeed)
    {
        var document = new EditorDocument();
        document.InsertTiles(0, new double[24]);
        using var renderer = PrepareRenderer(document, out var timing);

        // The transport and renderer can run without constructing an OpenGL window.
        var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
        PlaybackRate rate = configuredSpeed ? PlaybackRate.Configured : PlaybackRate.Normal;
        Set(editor, "_document", document);
        Set(editor, "_playback", renderer);
        Set(editor, "_playbackClock", new Stopwatch());
        Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults);
        Set(editor, "_playbackSpeed", 75.01d);
        Set(editor, "_appliedPlaybackSpeed", EditorCanvasInput.PlaybackMultiplier(75.01, rate));
        Set(editor, "_hasFloorSelection", false);
        Set(editor, "_manualPlay", manual);
        var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
        view.SetValue(editor, Enum.Parse(view.FieldType, manual ? "Manual" : "Auto"));
        Set(editor, "_displayedRevision", typeof(EditorWindow).GetProperty("CurrentPlaybackRevision", PrivateInstance)!.GetValue(editor));
        renderer.SetManualPlay(manual);
        renderer.Play();
        double paused = (timing.EntryTimes[3] + timing.EntryTimes[4]) / 2;
        renderer.Seek(paused);

        Toggle();
        Assert.That(renderer.IsPlaying, Is.False);
        Assert.That(renderer.PlayTime, Is.EqualTo(paused));

        Toggle();
        Call(editor, "UpdatePlayback", 0d);
        Assert.That(renderer.IsPlaying, Is.True);
        Assert.That(renderer.PlayTime, Is.EqualTo(paused));

        void Toggle()
        {
            if (shortcut) Call(editor, "StartFromShortcut", rate);
            else Call(editor, "TogglePlaybackTransport", rate, null);
        }
    }

    [TestCase(true), TestCase(false)]
    public unsafe void SpaceInFocusedOutputPreviewRespectsThePausePreference(bool allowSpacePause)
    {
        var context = ImGui.CreateContext();
        try
        {
            var document = new EditorDocument();
            document.InsertTiles(0, new double[8]);
            using var main = PrepareRenderer(document, out _);
            using var preview = PrepareRenderer(document, out _);
            using var calibration = new AudioCalibrationWindow();
            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_document", document);
            Set(editor, "_settingsWindow", new ApplicationSettingsWindow());
            Set(editor, "_audioCalibration", calibration);
            Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults with { AllowSpacePause = allowSpacePause });
            Set(editor, "_playback", main);
            Set(editor, "_multiTrackPreview", preview);
            Set(editor, "_multiTrackWindowFocused", true);
            Set(editor, "_multiTrackCanToggle", true);

            Call(editor, "ApplyPlaybackShortcuts", (KeyModifiers)0);
            Assert.That(preview.IsPlaying, Is.True);
            Assert.That(main.IsPlaying, Is.False);
            Assert.That(typeof(EditorWindow).GetField("_startPlayback", PrivateInstance)!.GetValue(editor), Is.False);
            Call(editor, "ApplyPlaybackShortcuts", (KeyModifiers)0);
            Assert.That(preview.IsPlaying, Is.EqualTo(!allowSpacePause));
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    [Test]
    public unsafe void DisablingSpacePauseStillStartsBranchPlaybackAndKeepsThePShortcut()
    {
        var context = ImGui.CreateContext();
        try
        {
            JObject root = BranchCompositionTests.MainChart();
            var document = EditorDocument.FromRoot(null, root);
            var track = BranchTrack.Create("branch-a", "Branch", 1, root) with
            {
                Source = BranchCompositionTests.Branch("branch-a", 1, new double[6]).Source,
            };
            track.Source["settings"]!["bpm"] = 150;
            document.AddBranch(track);
            using var main = PrepareRenderer(document, out var timing);
            Set(main, "_editorTimeline", timing);
            using var calibration = new AudioCalibrationWindow();
            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_settingsWindow", new ApplicationSettingsWindow());
            Set(editor, "_audioCalibration", calibration);
            Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults with { AllowSpacePause = false });
            Set(editor, "_playbackClock", new Stopwatch());
            Set(editor, "_document", document);
            Set(editor, "_playback", main);
            Set(editor, "_appliedPlaybackSpeed", 1d);
            Set(editor, "_displayedRevision", typeof(EditorWindow).GetProperty("CurrentPlaybackRevision", PrivateInstance)!.GetValue(editor));
            Set(editor, "_selectedDecorations", new HashSet<JObject>());
            Set(editor, "_branchEditor", EditorDocument.CreateBranchDocument(null, track.Source));
            Set(editor, "_activeBranchId", track.Id);
            Set(editor, "_branchHasFloorSelection", true);
            Set(editor, "_showBranchCanvas", true);
            var pane = typeof(EditorWindow).GetField("_activeCanvasPane", PrivateInstance)!;
            pane.SetValue(editor, Enum.Parse(pane.FieldType, "Branch"));
            Set(editor, "_branchFloor", 6);
            double mainEnd = main.Duration;

            Call(editor, "ApplyPlaybackShortcuts", (KeyModifiers)0);
            Call(editor, "UpdatePlayback", 0d);

            Assert.That(main.IsPlaying, Is.True);
            Assert.That(main.PlayTime, Is.EqualTo(timing.EntryTimes[1] + 2.4).Within(.00001));
            Assert.That(main.PlayTime, Is.GreaterThan(mainEnd));
            Assert.That(main.Duration, Is.GreaterThan(main.PlayTime));

            Call(editor, "ApplyPlaybackShortcuts", (KeyModifiers)0);
            Assert.That(main.IsPlaying, Is.True, "Space must not stop active branch playback when disabled.");
            Set(editor, "_queuedRateShortcut", PlaybackRate.Normal); // P uses this queue independently of Space.
            Call(editor, "ApplyPlaybackShortcuts", new object?[] { null });
            Assert.That(main.IsPlaying, Is.False, "P must still pause playback.");
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    [TestCase(true), TestCase(false)]
    public unsafe void SpaceDuringManualPlayPausesOrHitsAccordingToPreference(bool allowSpacePause)
    {
        var context = ImGui.CreateContext();
        try
        {
            var document = new EditorDocument();
            document.InsertTiles(0, new double[8]);
            using var renderer = PrepareRenderer(document, out _);
            using var calibration = new AudioCalibrationWindow();
            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_document", document);
            Set(editor, "_settingsWindow", new ApplicationSettingsWindow());
            Set(editor, "_audioCalibration", calibration);
            Set(editor, "_playback", renderer);
            Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults with { AllowSpacePause = allowSpacePause });
            Set(editor, "_playbackClock", Stopwatch.StartNew());
            var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
            view.SetValue(editor, Enum.Parse(view.FieldType, "Manual"));
            Set(editor, "_displayedRevision", typeof(EditorWindow).GetProperty("CurrentPlaybackRevision", PrivateInstance)!.GetValue(editor));
            renderer.SetManualPlay(true);
            renderer.Play();
            var args = new OpenTK.Windowing.Common.KeyboardKeyEventArgs(Keys.Space, 0, 0, false);
            Call(editor, "FeedPlaybackKey", args, true, .1);
            Call(editor, "FeedPlaybackKey", args, false, .2);
            Call(editor, "ApplyPlaybackShortcuts", (KeyModifiers)0);

            Assert.That(renderer.IsPlaying, Is.EqualTo(!allowSpacePause));
            Assert.That(renderer.PlayInput.Pending.ToArray().Select(e => (e.Code, e.Pressed)),
                Is.EqualTo(allowSpacePause ? Array.Empty<(int, bool)>() : new[] { ((int)Keys.Space, true), ((int)Keys.Space, false) }));
        }
        finally { ImGui.DestroyContext(context); }
    }

    [TestCase(false), TestCase(true)]
    public unsafe void DisablingSpacePauseStillDeliversInputEventsAndHonorsIgnoreInput(bool ignoreInput)
    {
        var context = ImGui.CreateContext();
        try
        {
            var root = JObject.Parse($$"""
                {"settings":{"version":19,"bpm":120},"angleData":[0,0,0,0],"actions":[
                  {"floor":0,"eventType":"SetInputEvent","target":"Confirm","state":"Down","targetEventTag":"press","ignoreInput":{{ignoreInput.ToString().ToLowerInvariant()}}},
                  {"floor":0,"eventType":"SetInputEvent","target":"Confirm","state":"Up","targetEventTag":"release"},
                  {"floor":0,"eventType":"MoveDecorations","tag":"art","eventTag":"press","positionOffset":[4,null]},
                  {"floor":0,"eventType":"MoveDecorations","tag":"art","eventTag":"release","positionOffset":[null,6]}
                ],"decorations":[{"floor":0,"eventType":"AddDecoration","decorationImage":"","tag":"art"}]}
                """);
            var document = EditorDocument.FromRoot(null, root);
            using var renderer = PrepareRenderer(document, out var timing);
            var events = PlaybackEventBinder.BindForPlayback(document.SnapshotForPlayback());
            var floors = document.SnapshotForPlayback().CreateFloors(default, usePositionTrack: false, calculateLegacyEntryTimes: false);
            var decorations = ImageDecorationTimeline.Build(events, floors, timing.EntryTimes, timing.FloorBpms,
                null, [], CancellationToken.None)!;
            Set(renderer, "_imageDecorations", decorations);
            using var calibration = new AudioCalibrationWindow();
            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_document", document);
            Set(editor, "_settingsWindow", new ApplicationSettingsWindow());
            Set(editor, "_audioCalibration", calibration);
            Set(editor, "_playback", renderer);
            Set(editor, "_applicationSettings", ApplicationSettings.EditorDefaults with { AllowSpacePause = false });
            Set(editor, "_playbackClock", Stopwatch.StartNew());
            var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
            Set(editor, "_displayedRevision", typeof(EditorWindow).GetProperty("CurrentPlaybackRevision", PrivateInstance)!.GetValue(editor));
            var args = new OpenTK.Windowing.Common.KeyboardKeyEventArgs(Keys.Space, 0, 0, false);

            foreach (string mode in new[] { "Auto", "Manual" })
            {
                renderer.Restart();
                renderer.SetManualPlay(mode == "Manual");
                renderer.Play();
                view.SetValue(editor, Enum.Parse(view.FieldType, mode));
                Assert.That(decorations.Items.Single().At(renderer.PlayTime).Position.X, Is.Zero);
                Call(editor, "FeedPlaybackKey", args, true, .1);
                Call(editor, "FeedPlaybackKey", args, false, .2);
                Assert.That(renderer.IsPlaying, Is.True);
                Assert.That(decorations.Items.Single().At(renderer.PlayTime).Position,
                    Is.EqualTo(new OpenTK.Mathematics.Vector2(4, 6)));
                Assert.That(renderer.PlayInput.PendingCount, Is.EqualTo(mode == "Manual" && !ignoreInput ? 2 : 0),
                    "ignoreInput consumes the hit while keeping both input effects.");
            }
        }
        finally { ImGui.DestroyContext(context); }
    }

    private static LevelRenderer PrepareRenderer(EditorDocument document, out LevelRenderer.PlaybackTimeline timing,
        bool externalClock = false)
    {
        var level = document.SnapshotForPlayback();
        var floors = level.CreateFloors(default, usePositionTrack: false, calculateLegacyEntryTimes: false);
        var events = PlaybackEventBinder.BindForPlayback(level);
        timing = LevelRenderer.BuildTimeline(level, floors, events);
        var renderer = new LevelRenderer { UseExternalPlaybackClock = externalClock };
        Set(renderer, "_level", level);
        Set(renderer, "_floors", floors);
        Set(renderer, "_settings", LevelPlaybackSettings.Read(level));
        Set(renderer, "_trackStates", FloorTrackStateResolver.ResolveForPlayback(level, floors, events, true, timing.FloorBpms));
        Set(renderer, "_manualTrack", new ManualTrack(floors, timing, events));
        typeof(LevelRenderer).GetProperty(nameof(LevelRenderer.FloorCount))!.SetValue(renderer, floors.Count);
        Call(renderer, "ApplyTimelineData", timing);
        return renderer;
    }

    [TestCase(true), TestCase(false)]
    [Explicit("Requires OpenAL. ALSOFT_DRIVERS=null works for unattended tests.")]
    public void BranchAudioStartsAtEntryOnNaturalPlaybackButHonorsASeek(bool naturalEntry)
    {
        Assert.That(AudioEngine.Initialize(), Is.True);
        try
        {
            JObject root = BranchCompositionTests.MainChart();
            var document = EditorDocument.FromRoot(null, root);
            var track = BranchTrack.Create("branch-a", "Branch", 1, root) with { Source = (JObject)root.DeepClone() };
            document.AddBranch(track);
            var branchDocument = EditorDocument.CreateBranchDocument(null, track.Source);
            using var main = PrepareRenderer(document, out var mainTiming);
            using var branch = PrepareRenderer(branchDocument, out var branchTiming, externalClock: true);
            Set(main, "_editorTimeline", mainTiming);
            Set(branch, "_editorTimeline", branchTiming);
            var clip = new AudioClip();
            Set(branch, "_hitsound", clip);
            Assert.That(clip.LoadDecoded(new DecodedAudio { Pcm = new byte[96000], Channels = 1, SampleRate = 48000 }), Is.True);
            Set(branch, "_audioAvailable", true);
            Set(branch, "_audioBackendReady", true);

            var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
            Set(editor, "_document", document);
            Set(editor, "_playback", main);
            Set(editor, "_playbackClock", new Stopwatch());
            Set(editor, "_applicationSettings", ApplicationSettings.PlayerDefaults);
            Set(editor, "_branchEditor", branchDocument);
            Set(editor, "_activeBranchId", track.Id);
            Set(editor, "_branchPlayback", branch);
            Set(editor, "_branchLoadedVersion", branchDocument.ChangeVersion);
            Set(editor, "_branchLoadedPlaybackRate", main.PlaybackRate);
            Set(editor, "_branchLoadedMainEntries", mainTiming.EntryTimes);
            Set(editor, "_branchLoadedAnchor", track.AnchorFloor);
            var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
            view.SetValue(editor, Enum.Parse(view.FieldType, "Auto"));

            double anchor = mainTiming.EntryTimes[track.AnchorFloor];
            main.Seek(anchor - .05);
            main.Play();
            Call(editor, "UpdateBranchPlayback");
            Assert.That(clip.IsOutputPlaying, Is.False);

            // Leave the branch canvas waiting for a rendered frame in both cases.
            if (naturalEntry) Set(main, "_playTime", anchor + .2);
            else main.Seek(anchor + .2);
            Set(branch, "_prepareSeekFrame", true);
            Call(editor, "UpdateBranchPlayback");
            Assert.Multiple(() =>
            {
                Assert.That(branch.PlayTime, Is.EqualTo(.2).Within(1e-8));
                Assert.That(clip.IsOutputPlaying, Is.True);
                if (naturalEntry)
                    Assert.That(clip.Position, Is.LessThan(.15), "The first hit must start near the entry, not the late visual frame");
                else
                    Assert.That(clip.Position, Is.GreaterThanOrEqualTo(.199), "An intentional seek must not replay the first hit");
            });
        }
        finally
        {
            AudioEngine.Shutdown();
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReturningToEditCentersTheBranchOnItsReachedTile(bool selectReachedTile)
    {
        JObject root = BranchCompositionTests.MainChart();
        var mainDocument = EditorDocument.FromRoot(null, root);
        var track = BranchTrack.Create("branch-a", "Branch", 1, root) with { Source = (JObject)root.DeepClone() };
        mainDocument.AddBranch(track);
        var branchDocument = EditorDocument.CreateBranchDocument(null, track.Source);
        using var main = PrepareRenderer(mainDocument, out var mainTiming);
        using var branch = PrepareRenderer(branchDocument, out var branchTiming);
        Set(main, "_editorTimeline", mainTiming);
        Set(branch, "_editorTimeline", branchTiming);
        branch.Seek(branchTiming.EntryTimes[2] + .1);
        branch.Play();
        Assert.That(branch.CurrentIndex, Is.EqualTo(2));

        var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
        Set(editor, "_document", mainDocument);
        Set(editor, "_playback", main);
        Set(editor, "_playbackClock", new Stopwatch());
        Set(editor, "_applicationSettings", ApplicationSettings.PlayerDefaults);
        Set(editor, "_branchEditor", branchDocument);
        Set(editor, "_showBranchCanvas", true);
        var pane = typeof(EditorWindow).GetField("_activeCanvasPane", PrivateInstance)!;
        pane.SetValue(editor, Enum.Parse(pane.FieldType, "Branch"));
        Set(editor, "_activeBranchId", track.Id);
        Set(editor, "_branchPlayback", branch);
        Set(editor, "_branchFloor", 1);
        Set(editor, "_branchLoadedVersion", branchDocument.ChangeVersion);
        Set(editor, "_branchLoadedPlaybackRate", main.PlaybackRate);
        Set(editor, "_branchLoadedMainEntries", mainTiming.EntryTimes);
        Set(editor, "_branchLoadedAnchor", track.AnchorFloor);
        Set(editor, "_branchFollowSeekRevision", main.PlaybackSeekRevision);
        var view = typeof(EditorWindow).GetField("_playbackView", PrivateInstance)!;
        view.SetValue(editor, Enum.Parse(view.FieldType, "Auto"));

        Call(editor, "ReturnToEdit", selectReachedTile);
        Call(editor, "UpdateBranchPlayback");
        Assert.That(branch.IsPlaying, Is.False);
        Assert.That(branch.Camera.Position, Is.EqualTo(branch.DecorationFloor(2, false).Center));
        Assert.That(typeof(EditorWindow).GetField("_branchFloor", PrivateInstance)!.GetValue(editor),
            Is.EqualTo(selectReachedTile ? 2 : 1));
        // Loading the normal-speed preview invalidates the last render selection.
        branch.ResetView();
        Set(editor, "_branchSelectedFloor", -1);
        Call(editor, "UpdateBranchPlayback");
        Assert.That(branch.Camera.Position, Is.EqualTo(branch.DecorationFloor(2, false).Center));
    }

    private static void Set(object target, string name, object? value) =>
        target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);

    private static void Call(object target, string name, params object?[] arguments) =>
        target.GetType().GetMethod(name, PrivateInstance)!.Invoke(target, arguments);
}
