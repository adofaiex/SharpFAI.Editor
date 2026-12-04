using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using SharpFAI.Editor.Canvas;
using SharpFAI.Editor.Chart;
using SharpFAI.Player;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Player.Engine.Play;
using SharpFAI.Util;

namespace SharpFAI.Editor.Tests;

public sealed class PlaybackTransportTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    public void ResumingWithoutATileSelectionKeepsTheExactPlayhead(bool manual, bool shortcut, bool configuredSpeed)
    {
        var document = new EditorDocument();
        document.InsertTiles(0, new double[24]);
        var level = document.SnapshotForPlayback();
        var floors = level.CreateFloors();
        var events = PlaybackEventBinder.BindForPlayback(level);
        var timing = LevelRenderer.BuildTimeline(level, floors, events);
        using var renderer = new LevelRenderer();
        Set(renderer, "_level", level);
        Set(renderer, "_floors", floors);
        Set(renderer, "_settings", LevelPlaybackSettings.Read(level));
        Set(renderer, "_manualTrack", new ManualTrack(floors, timing, events));
        typeof(LevelRenderer).GetProperty(nameof(LevelRenderer.FloorCount))!.SetValue(renderer, floors.Count);
        Call(renderer, "ApplyTimelineData", timing);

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
        Call(editor, "UpdatePlayback");
        Assert.That(renderer.IsPlaying, Is.True);
        Assert.That(renderer.PlayTime, Is.EqualTo(paused));

        void Toggle()
        {
            if (shortcut) Call(editor, "StartFromShortcut", rate);
            else Call(editor, "TogglePlaybackTransport", rate, null);
        }
    }

    private static void Set(object target, string name, object? value) =>
        target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);

    private static void Call(object target, string name, params object?[] arguments) =>
        target.GetType().GetMethod(name, PrivateInstance)!.Invoke(target, arguments);
}
