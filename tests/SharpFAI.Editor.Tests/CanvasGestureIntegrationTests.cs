using System.Globalization;
using System.Reflection;
using ImGui4NET;
using NUnit.Framework;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Remote;
using SharpFAI.ModApi;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor.Tests;

public sealed class CanvasGestureIntegrationTests
{
    [TestCase(false), TestCase(true), Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public unsafe void RightHeldLeftClickConfirmsExtensionAndOnlyAltHHidesUi(bool windowed)
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-gesture-").AsScope();
        string? previousData = Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY");
        string? previousSettings = Environment.GetEnvironmentVariable("SHARPFAI_SETTINGS_FILE");
        bool previousCheck = GLFWProvider.CheckForMainThread;
        var language = L.Language;
        EditorWindow? window = null;
        bool loaded = false;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", root.Path);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", null);
            GLFWProvider.CheckForMainThread = false;
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            PlaybackAudio.Configure(typeof(EditorWindow).Assembly, true);
            var document = new EditorDocument();
            window = new(new NativeWindowSettings
            {
                ClientSize = new(1440, 860), StartVisible = false, StartFocused = false,
                APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
            }, new EditorCatalog(null), document, "zh-Hans") { DisableMods = true };
            window.MakeCurrent();
            Call("OnLoad");
            loaded = true;
            if (windowed) Call("SetMainCanvasWindowed", true);
            WaitForScene();
            for (int i = 0; i < 5; i++) Frame();
            Call("SelectFloor", document.LastFloor, true);
            Frame();
            using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            var renderer = Get<LevelRenderer>("_playback");
            Assert.That(renderer.TryGetFloorCenter(document.LastFloor, out Vector2 pivot), Is.True);
            var pixel = renderer.Camera.WorldToScreen(pivot);
            var min = Get<ImVec2>("_mainCanvasContentMin");
            double x = (min.x + pixel.X + 150) / window.ClientSize.X;
            double y = (min.y + pixel.Y) / window.ClientSize.Y;
            Send(new(EditorWindowInputKind.Move, X: x, Y: y));
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Button: 2, Down: true));
            Assert.That(Get<bool>("_freeAngle"), Is.True, "Right press must start the direction preview.");
            int count = document.LastFloor;
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Down: true));
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Down: false));
            Assert.That(document.LastFloor, Is.EqualTo(count + 1), "Left click while holding right must insert one tile.");
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Button: 2, Down: false));
            WaitForScene();
            Send(new(EditorWindowInputKind.Key, KeyCode: "ControlLeft", Down: true));
            Send(new(EditorWindowInputKind.Key, KeyCode: "KeyZ", Down: true));
            Send(new(EditorWindowInputKind.Key, KeyCode: "KeyZ", Down: false));
            Send(new(EditorWindowInputKind.Key, KeyCode: "ControlLeft", Down: false));
            Assert.That(document.LastFloor, Is.EqualTo(count), "Extension must be one undoable edit.");
            WaitForScene();
            renderer = Get<LevelRenderer>("_playback");
            Assert.That(renderer.TryGetFloorCenter(document.LastFloor, out pivot), Is.True);
            pixel = renderer.Camera.WorldToScreen(pivot);
            min = Get<ImVec2>("_mainCanvasContentMin");
            x = (min.x + pixel.X + 80) / window.ClientSize.X;
            y = (min.y + pixel.Y - 60) / window.ClientSize.Y;
            Send(new(EditorWindowInputKind.Key, KeyCode: "ShiftLeft", Down: true));
            Send(new(EditorWindowInputKind.Move, X: x, Y: y));
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Button: 2, Down: true));
            Assert.That(Get<bool>("_freeAngle"), Is.True, "Shift+right press must start the free-angle preview.");
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Down: true));
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Down: false));
            Assert.That(document.LastFloor, Is.EqualTo(count + 1));
            double insertedAngle = document.IncomingAngle(document.LastFloor);
            Assert.That(insertedAngle, Is.EqualTo(Math.Atan2(60, 80) * 180 / Math.PI).Within(1),
                "Shift must preserve the arbitrary extension angle.");
            Assert.That(insertedAngle, Is.Not.EqualTo(45).Within(1), "Shift must avoid direction snapping.");
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Button: 2, Down: false));
            Send(new(EditorWindowInputKind.Key, KeyCode: "ShiftLeft", Down: false));
            WaitForScene();
            Send(new(EditorWindowInputKind.Key, KeyCode: "KeyH", Down: true));
            Send(new(EditorWindowInputKind.Key, KeyCode: "KeyH", Down: false));
            Assert.That(Get<bool>("_canvasOnly"), Is.False, "Unmodified H must leave the UI visible.");
            AltH();
            Assert.That(Get<bool>("_canvasOnly"), Is.True);
            Send(new(EditorWindowInputKind.Move, X: .5, Y: .5));
            Send(new(EditorWindowInputKind.Button, X: .5, Y: .5, Down: true));
            Send(new(EditorWindowInputKind.Button, X: .5, Y: .5, Down: false));

            var canvas = ImGui.FindWindowByName("###chart-only");
            var exit = ImGui.FindWindowByName("###glass-zen-exit");
            Assert.That(canvas != null && exit != null && exit->Active != 0, Is.True);
            var drawLists = ImGui.GetDrawData()->CmdLists.AsSpan();
            int canvasLayer = -1, exitLayer = -1;
            for (int i = 0; i < drawLists.Length; i++)
            {
                if ((ImDrawList*)drawLists[i] == canvas->DrawList) canvasLayer = i;
                if ((ImDrawList*)drawLists[i] == exit->DrawList) exitLayer = i;
            }
            Assert.That(canvasLayer, Is.GreaterThanOrEqualTo(0));
            Assert.That(exitLayer, Is.GreaterThan(canvasLayer),
                "A canvas click must leave the exit button above the chart.");

            double exitX = (exit->Pos.x + exit->Size.x * .5) / window.ClientSize.X;
            double exitY = (exit->Pos.y + exit->Size.y * .5) / window.ClientSize.Y;
            Send(new(EditorWindowInputKind.Move, X: exitX, Y: exitY));
            Send(new(EditorWindowInputKind.Button, X: exitX, Y: exitY, Down: true));
            Send(new(EditorWindowInputKind.Button, X: exitX, Y: exitY, Down: false));
            Frame();
            Assert.That(Get<bool>("_canvasOnly"), Is.False, "The exit button must still accept clicks.");

            AltH();
            Assert.That(Get<bool>("_canvasOnly"), Is.True);
            AltH();
            Assert.That(Get<bool>("_canvasOnly"), Is.False);

            void Send(EditorWindowInput input)
            {
                stream.SendInputAsync(input, default).AsTask().GetAwaiter().GetResult();
                Frame();
            }
            void AltH()
            {
                Send(new(EditorWindowInputKind.Key, KeyCode: "AltLeft", Down: true));
                Send(new(EditorWindowInputKind.Key, KeyCode: "KeyH", Down: true));
                Send(new(EditorWindowInputKind.Key, KeyCode: "KeyH", Down: false));
                Send(new(EditorWindowInputKind.Key, KeyCode: "AltLeft", Down: false));
            }
        }
        finally
        {
            if (loaded) Call("OnUnload");
            window?.Dispose();
            GLFWProvider.CheckForMainThread = previousCheck;
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", previousData);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", previousSettings);
            L.Language = language;
        }

        T Get<T>(string name) => (T)(typeof(EditorWindow).GetField(name, flags)?.GetValue(window) ??
            typeof(EditorWindow).GetProperty(name, flags)!.GetValue(window))!;
        void Call(string name, params object[] args) => typeof(EditorWindow).GetMethod(name, flags)!.Invoke(window, args);
        void Frame() => Call("OnRenderFrame", new FrameEventArgs(1d / 60));
        void WaitForScene()
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            do
            {
                Frame();
                if (Get<bool>("HasCurrentPlayback") && !Get<bool>("_playbackFramePending")) return;
                Thread.Sleep(5);
            } while (DateTime.UtcNow < deadline);
            Assert.Fail("The scene must finish loading.");
        }
    }
}
