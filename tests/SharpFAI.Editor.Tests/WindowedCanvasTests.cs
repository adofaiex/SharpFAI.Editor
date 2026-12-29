using System.Globalization;
using System.Reflection;
using ImGui4NET;
using NUnit.Framework;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Remote;
using SharpFAI.ModApi;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SharpFAI.Editor.Tests;

public sealed class WindowedCanvasTests
{
    [Test, Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public unsafe void MainCanvasDocksFloatsMaximizesAndRestoresWithoutReplacingTheScene()
    {
        string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "WindowedCanvasSmoke", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string? previousData = Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY");
        string? previousSettings = Environment.GetEnvironmentVariable("SHARPFAI_SETTINGS_FILE");
        bool checkThread = GLFWProvider.CheckForMainThread;
        var language = L.Language;
        EditorWindow? window = null;
        bool loaded = false;
        try
        {
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", directory);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", null);
            GLFWProvider.CheckForMainThread = false;
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            PlaybackAudio.Configure(typeof(EditorWindow).Assembly, true);
            var document = new EditorDocument();
            document.InsertTiles(0, [0, 0, 0, 90, 90, 180, 180, 270]);
            Start(document);
            WaitForScene();
            var renderer = Get<LevelRenderer>("_playback");
            int floor = Get<int>("_floor");
            float zoom = renderer.Camera.Zoom;
            var cameraPosition = renderer.Camera.Position;
            void AssertScene()
            {
                Assert.That(Get<LevelRenderer>("_playback"), Is.SameAs(renderer));
                Assert.That(Get<int>("_floor"), Is.EqualTo(floor));
                Assert.That(renderer.Camera.Zoom, Is.EqualTo(zoom).Within(.001));
                Assert.That(renderer.Camera.Position, Is.EqualTo(cameraPosition));
                Assert.That(Get<bool>("_playbackFrameAvailable"), Is.True);
            }
            var settings = Geometry("###settings");
            var speedTimeout = typeof(EditorWindow).GetField("_showSpeedUntil", BindingFlags.Instance | BindingFlags.NonPublic)!;
            speedTimeout.SetValue(window, double.PositiveInfinity);
            Save("background.png");
            var center = ImGui.DockBuilderGetNode(GlassDockLayout.Id)->CentralNode;
            AssertSpeedVisible(center->Pos.x + center->Size.x, center->Pos.y + center->Size.y);

            Invoke("SetMainCanvasWindowed", true);
            Frames();
            var main = ImGui.FindWindowByName("###main-canvas");
            Assert.That(main == null, Is.False);
            Assert.That(main->DockId, Is.Not.Zero);
            Assert.That(main->DockId, Is.EqualTo(ImGui.DockBuilderGetNode(GlassDockLayout.Id)->CentralNode->ID));
            Assert.That(Geometry("###settings"), Is.EqualTo(settings), "Enabling the canvas must preserve other panels.");
            AssertScene();
            AssertContentInput("###main-canvas");
            Assert.That(Get<int>("_playbackWidth"), Is.LessThan(window!.ClientSize.X));
            Save("docked.png");
            var content = Get<ImVec2>("_mainCanvasContentMax");
            AssertSpeedVisible(content.x, content.y);
            speedTimeout.SetValue(window, 0d);

            typeof(EditorWindow).GetField("_openUserGuide", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, true);
            Frames(3);
            var guide = ImGui.FindWindowByName("###user-guide");
            Assert.That(guide != null && guide->Active != 0, Is.True);
            Save("user-guide.png");
            using (var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!)
            {
                float x = guide->Pos.x + guide->Size.x * .25f;
                float y = guide->Pos.y + guide->TitleBarHeight + guide->WindowPadding.y + ImGui.GetFrameHeight() * .5f;
                Send(stream, EditorWindowInputKind.Move, x, y);
                Send(stream, EditorWindowInputKind.Button, x, y, true);
                Send(stream, EditorWindowInputKind.Button, x, y);
                stream.SendInputAsync(new(EditorWindowInputKind.Text, Text: "Ctrl+Shift+S"), default)
                    .AsTask().GetAwaiter().GetResult();
                Frames(2);
                Assert.That(Get<UserGuide.Chapter[]>("_guideResults").Select(c => c.Title), Does.Contain("快捷键速查"));
                Assert.That(Get<string>("_guideSearch"), Is.EqualTo("Ctrl+Shift+S"));
                y = guide->Pos.y + guide->Size.y * .8f;
                Send(stream, EditorWindowInputKind.Move, x, y);
                Send(stream, EditorWindowInputKind.Button, x, y, true);
                Send(stream, EditorWindowInputKind.Button, x, y);
            }
            Save("user-guide-search.png");
            using (var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!)
            {
                foreach (bool down in new[] { true, false })
                {
                    stream.SendInputAsync(new(EditorWindowInputKind.Key, KeyCode: "Escape", Down: down), default)
                        .AsTask().GetAwaiter().GetResult();
                    Frame();
                }
            }
            Assert.That(guide->Active, Is.Zero);
            AssertScene();

            Invoke("PlaceMainCanvas", false);
            Frames();
            Assert.That(ImGui.FindWindowByName("###main-canvas")->DockId, Is.Zero);
            AssertContentInput("###main-canvas");
            Save("floating.png");
            var floating = Geometry("###main-canvas");

            // Exercise actual native title dragging through the editor input service.
            using (var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!)
            {
                float x = floating.X + 100, y = floating.Y + 9;
                Send(stream, EditorWindowInputKind.Move, x, y);
                Send(stream, EditorWindowInputKind.Button, x, y, true);
                Send(stream, EditorWindowInputKind.Move, x + 30, y + 24);
                Send(stream, EditorWindowInputKind.Button, x + 30, y + 24, false);
            }
            Frames();
            floating = Geometry("###main-canvas");
            Assert.That(floating.X, Is.GreaterThan(settings.X + 100));
            AssertContentInput("###main-canvas");
            AssertScene();

            Invoke("SetMainCanvasMaximized", true);
            Frames();
            var maximized = Geometry("###main-canvas-maximized");
            Assert.That(maximized.Width, Is.EqualTo(Get<GlassWorkspaceBounds>("GlassBounds").ContentWidth).Within(1));
            Assert.That(maximized.Height, Is.EqualTo(Get<GlassWorkspaceBounds>("GlassBounds").ContentHeight).Within(1));
            AssertContentInput("###main-canvas-maximized");
            Assert.That(Geometry("###main-canvas"), Is.EqualTo(floating), "Maximizing must retain the normal placement.");
            AssertScene();
            Save("maximized.png");
            Invoke("SetCanvasOnly", true);
            Frames();
            AssertContentInput("###chart-only");
            Invoke("SetCanvasOnly", false);
            Frames();
            Assert.That(Get<GlassWorkspacePreferences>("_glassPreferences").CanvasMaximized, Is.True);
            Invoke("SetMainCanvasMaximized", false);
            Frames();
            Assert.That(Geometry("###main-canvas"), Is.EqualTo(floating));
            AssertScene();

            // A maximized restart must still retain the normal window for Restore.
            Invoke("SetMainCanvasMaximized", true);
            Frames();
            Stop();
            Start(new EditorDocument());
            Frames(8);
            Assert.That(Get<GlassWorkspacePreferences>("_glassPreferences").CanvasMaximized, Is.True);
            Invoke("SetMainCanvasMaximized", false);
            Frames();
            Assert.That(Geometry("###main-canvas"), Is.EqualTo(floating));
            Save("restored-without-chart.png");

            Invoke("SetMainCanvasWindowed", false);
            Frames();
            Stop();
            Start(new EditorDocument());
            Frames();
            Assert.That(Get<GlassWorkspacePreferences>("_glassPreferences").WindowedCanvas, Is.False);
            Invoke("SetMainCanvasWindowed", true);
            Frames();
            Assert.That(Geometry("###main-canvas"), Is.EqualTo(floating), "Background mode must not overwrite saved canvas placement.");
            WaitForScene();

            // Simulate mobile UI scale and use the enlarged in-canvas resize handle.
            ImGui.GetIO()->ConfigFlags |= (int)ImGuiConfigFlags.ImGuiConfigFlags_IsTouchScreen;
            Invoke("ApplyUiScale", 2f);
            Frames();
            var gripMin = Get<ImVec2>("_mainCanvasResizeMin");
            var gripMax = Get<ImVec2>("_mainCanvasResizeMax");
            Assert.That(gripMax.x - gripMin.x, Is.EqualTo(56));
            Assert.That(Receives((gripMin.x + gripMax.x) * .5f, (gripMin.y + gripMax.y) * .5f), Is.False,
                "A touch on the resize handle must not become a gameplay hit.");
            var beforeResize = Geometry("###main-canvas");
            using (var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!)
            {
                float x = (gripMin.x + gripMax.x) * .5f, y = (gripMin.y + gripMax.y) * .5f;
                Send(stream, EditorWindowInputKind.Move, x, y);
                Send(stream, EditorWindowInputKind.Button, x, y, true);
                Send(stream, EditorWindowInputKind.Move, x - 60, y - 40);
                Send(stream, EditorWindowInputKind.Button, x - 60, y - 40, false);
            }
            Frames();
            Assert.That(Geometry("###main-canvas").Width, Is.LessThan(beforeResize.Width));
            Assert.That(Geometry("###main-canvas").Height, Is.LessThan(beforeResize.Height));
            AssertContentInput("###main-canvas");
            Save("touch-window.png");
            Invoke("PlaceMainCanvas", true);
            Frames();
            Assert.That(ImGui.FindWindowByName("###main-canvas")->DockId, Is.Not.Zero);
            Assert.That(GL.GetError(), Is.EqualTo(ErrorCode.NoError));
        }
        finally
        {
            Stop();
            GLFWProvider.CheckForMainThread = checkThread;
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", previousData);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", previousSettings);
            L.Language = language;
        }

        void AssertSpeedVisible(float right, float bottom)
        {
            var foreground = ImGui.GetForegroundDrawList(ImGui.GetMainViewport());
            int vertices = 0;
            foreach (var vertex in foreground->VtxBuffer.AsSpan())
                if (vertex.pos.x > right - 150 && vertex.pos.x < right &&
                    vertex.pos.y > bottom - 60 && vertex.pos.y < bottom && (vertex.col >> 24) > 0)
                    vertices++;
            Assert.That(vertices, Is.GreaterThan(16), "Speed text must be in front of the panels in the visible canvas.");
        }

        void AssertContentInput(string name)
        {
            var min = Get<ImVec2>("_mainCanvasContentMin");
            var max = Get<ImVec2>("_mainCanvasContentMax");
            var panel = ImGui.FindWindowByName(name);
            Assert.That(Get<uint>("_mainCanvasInputWindowId"), Is.EqualTo(panel->ID));
            Assert.That(Receives((min.x + max.x) * .5f, (min.y + max.y) * .5f), Is.True);
            Assert.That(Receives(min.x, min.y - 4), Is.False, "Title and toolbar touches belong to the UI.");
            Assert.That(Receives(max.x + 2, max.y + 2), Is.False);
            Assert.That(Get<int>("_playbackWidth"), Is.EqualTo((int)(max.x - min.x)));
            Assert.That(Get<int>("_playbackHeight"), Is.EqualTo((int)(max.y - min.y)));
        }

        bool Receives(float x, float y) => (bool)Call("PlaybackCanvasReceivesPoint", x, y)!;
        void Start(EditorDocument document)
        {
            window = new(new NativeWindowSettings
            {
                ClientSize = new(1440, 860), StartVisible = false, StartFocused = false,
                APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
            }, new EditorCatalog(null), document, "zh-Hans") { DisableMods = true };
            window.MakeCurrent();
            Invoke("OnLoad");
            loaded = true;
        }
        void Stop()
        {
            if (loaded) Invoke("OnUnload");
            loaded = false;
            window?.Dispose();
            window = null;
        }
        object? Call(string name, params object[] args)
        {
            try { return typeof(EditorWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args); }
            catch (TargetInvocationException error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); return null; }
        }
        void Invoke(string name, params object[] args) => Call(name, args);
        T Get<T>(string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            return (T)(typeof(EditorWindow).GetField(name, flags)?.GetValue(window) ?? typeof(EditorWindow).GetProperty(name, flags)!.GetValue(window))!;
        }
        void Frame() => Invoke("OnRenderFrame", new FrameEventArgs(1d / 60));
        void Frames(int count = 5) { for (int i = 0; i < count; i++) Frame(); }
        void WaitForScene()
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            do { Frame(); if (Get<bool>("HasCurrentPlayback") && !Get<bool>("_playbackFramePending")) return; Thread.Sleep(5); }
            while (DateTime.UtcNow < deadline);
            Assert.Fail("The initial scene must finish loading.");
        }
        (float X, float Y, float Width, float Height, uint Dock) Geometry(string name)
        {
            var panel = ImGui.FindWindowByName(name);
            Assert.That(panel == null, Is.False, name);
            return (panel->Pos.x, panel->Pos.y, panel->SizeFull.x, panel->SizeFull.y, panel->DockId);
        }
        void Send(IEditorWindowStreamSession stream, EditorWindowInputKind kind, float x, float y, bool down = false)
        {
            stream.SendInputAsync(new(kind, X: x / window!.ClientSize.X, Y: y / window.ClientSize.Y, Down: down), default)
                .AsTask().GetAwaiter().GetResult();
            Frame();
        }
        void Save(string name)
        {
            using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var capture = stream.CaptureAsync(cancel.Token).AsTask();
            Frame();
            var frame = capture.GetAwaiter().GetResult();
            using var image = Image.LoadPixelData<Rgba32>(frame.Data, frame.Width, frame.Height);
            string path = Path.Combine(directory, name);
            image.SaveAsPng(path);
            TestContext.AddTestAttachment(path);
        }
    }
}
