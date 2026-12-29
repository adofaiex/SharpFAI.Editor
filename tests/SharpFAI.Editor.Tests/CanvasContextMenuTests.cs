using System.Globalization;
using System.Reflection;
using ImGui4NET;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Remote;
using SharpFAI.Editor.Storage;
using SharpFAI.ModApi;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SharpFAI.Editor.Tests;

public sealed class CanvasContextMenuTests
{
    [TestCase(false), TestCase(true), Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public unsafe void SelectionMenuKeepsLabelsInsideItsRoundedSurface(bool multiple)
    {
        string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "CanvasContextMenuSmoke",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string? previousData = Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY");
        string? previousSettings = Environment.GetEnvironmentVariable("SHARPFAI_SETTINGS_FILE");
        bool previousCheck = GLFWProvider.CheckForMainThread;
        var language = L.Language;
        EditorWindow? window = null;
        IEditorWindowStreamSession? stream = null;
        bool loaded = false;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", directory);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", null);
            GLFWProvider.CheckForMainThread = false;
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            PlaybackAudio.Configure(typeof(EditorWindow).Assembly, true);
            var document = new EditorDocument();
            document.InsertTiles(0, [0, 90, 90, 180, 180, 270]);
            if (multiple)
            {
                document.PasteEvents(document.LastFloor - 2, [JObject.Parse("{eventType:'Twirl'}")], false);
                document.PasteEvents(document.LastFloor - 1, [JObject.Parse("{eventType:'SetSpeed',beatsPerMinute:120}")], false);
                document.AddModEvent("test/flash", new("Flash", 1, []), document.LastFloor);
            }
            window = new(new NativeWindowSettings
            {
                ClientSize = new(1440, 860), StartVisible = false, StartFocused = false,
                APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
            }, new EditorCatalog(null), document, "zh-Hans") { DisableMods = true };
            window.MakeCurrent();
            Call("OnLoad");
            loaded = true;
            if (!multiple) Call("SetMainCanvasWindowed", true);
            WaitForScene();
            for (int i = 0; i < 5; i++) Frame();

            Call("SelectFloor", document.LastFloor, true);
            Frame();
            if (multiple) Call("SelectFloorFromView", document.LastFloor - 2, true);
            Frame();
            var renderer = Get<LevelRenderer>("_playback");
            Assert.That(renderer.TryGetFloorCenter(document.LastFloor, out Vector2 pivot), Is.True);
            Vector2 pixel = renderer.Camera.WorldToScreen(pivot);
            var min = Get<ImVec2>("_mainCanvasContentMin");
            var max = Get<ImVec2>("_mainCanvasContentMax");
            float scaleX = Get<int>("_playbackWidth") / (max.x - min.x);
            float scaleY = Get<int>("_playbackHeight") / (max.y - min.y);
            double x = (min.x + pixel.X / scaleX) / window.ClientSize.X;
            double y = (min.y + pixel.Y / scaleY) / window.ClientSize.Y;
            stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            Send(new(EditorWindowInputKind.Move, X: x, Y: y));
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Button: 2, Down: true));
            Send(new(EditorWindowInputKind.Button, X: x, Y: y, Button: 2));
            Frame();

            Capture(multiple ? "multi-menu.png" : "single-menu.png");

            var popups = ImGui.GetCurrentContext()->OpenPopupStack;
            Assert.That(popups.Size, Is.EqualTo(1));
            var popup = popups.Data[0].Window;
            Assert.That(popup != null && popup->Active != 0, Is.True);
            float scale = Get<float>("_uiScale");
            Assert.That(popup->WindowPadding.x, Is.GreaterThanOrEqualTo(11 * scale));
            Assert.That(popup->WindowPadding.y, Is.GreaterThanOrEqualTo(8 * scale));
            var label = ImGui.CalcTextSize(multiple ? "添加 / 编辑变速包络…" : "导入谱面…");
            Assert.That(popup->Size.x, Is.GreaterThanOrEqualTo(label.x + 2 * popup->WindowPadding.x - 1));
            Assert.That(popup->Size.y, Is.GreaterThanOrEqualTo(label.y * (multiple ? 2 : 1) + 2 * popup->WindowPadding.y - 1));
            Assert.That(Get<bool>("_freeAngle"), Is.False, "The selected-tile menu must not start free-angle placement.");
            if (multiple)
            {
                double menuX = (popup->Pos.x + popup->Size.x / 2) / window.ClientSize.X;
                double menuY = (popup->Pos.y + popup->WindowPadding.y + label.y / 2) / window.ClientSize.Y;
                Send(new(EditorWindowInputKind.Move, X: menuX, Y: menuY));
                Send(new(EditorWindowInputKind.Button, X: menuX, Y: menuY, Down: true));
                Send(new(EditorWindowInputKind.Button, X: menuX, Y: menuY, Down: false));
                Frame();
                Frame();
                Assert.That(Get<TrackFavorite>("_favoriteDraft")?.Track.EventCount, Is.EqualTo(3));
                CheckGlass("###track-favorite-dialog");
                Send(new(EditorWindowInputKind.Text, Text: "测试轨道"));
                Frame();
                Assert.That(Get<TrackFavorite>("_favoriteDraft")?.Name, Is.EqualTo("测试轨道"));
                Send(new(EditorWindowInputKind.Key, KeyCode: "Enter", Down: true));
                Send(new(EditorWindowInputKind.Key, KeyCode: "Enter", Down: false));
                Frame();
                Assert.That(Get<bool>("_showTrackFavorites"), Is.True);
                var store = new TrackFavorites(Path.Combine(directory, "TrackFavorites"));
                Assert.That(store.Load(), Is.Zero);
                var saved = store.Items.Single();
                Assert.That(saved.Name, Is.EqualTo("测试轨道"));
                Assert.That(saved.Track.EventCount, Is.EqualTo(3));
                Assert.That(saved.Track.Angles, Has.Length.EqualTo(3));
                Capture("event-icons.png");
                CheckGlass("###track-favorites");
                var previous = document.SnapshotForPlayback().root;
                Call("StartFavoriteEdit", saved);
                var draft = Get<EditorDocument>("_document");
                Assert.That(draft, Is.Not.SameAs(document));
                WaitForScene();
                Capture("editing.png");
                draft.InsertTiles(3, [90]);
                draft.PasteEvents(4, [JObject.Parse("{eventType:'Bookmark'}")], false);
                Send(new(EditorWindowInputKind.Key, KeyCode: "ControlLeft", Down: true));
                Send(new(EditorWindowInputKind.Key, KeyCode: "KeyS", Down: true));
                Send(new(EditorWindowInputKind.Key, KeyCode: "KeyS", Down: false));
                Send(new(EditorWindowInputKind.Key, KeyCode: "ControlLeft", Down: false));
                Assert.That(Get<EditorDocument>("_document"), Is.SameAs(document));
                Assert.That(Get<int>("_floor"), Is.EqualTo(document.LastFloor - 2));
                Assert.That(Get<int>("_rangeAnchor"), Is.EqualTo(document.LastFloor));
                Assert.That(JToken.DeepEquals(document.SnapshotForPlayback().root, previous), Is.True);
                Assert.That(document.Modified, Is.True);
                Assert.That(store.Load(), Is.Zero);
                Assert.That(store.Items.Single().Track.Angles, Has.Length.EqualTo(4));
                Assert.That(store.Items.Single().Track.EventCount, Is.EqualTo(4));
                Call("StartFavoriteEdit", store.Items.Single());
                Get<EditorDocument>("_document").InsertTiles(4, [45]);
                Call("ReturnFromFavorite");
                Call("FinishConfirmation", true);
                Assert.That(Get<EditorDocument>("_document"), Is.SameAs(document));
                Assert.That(store.Load(), Is.Zero);
                Assert.That(store.Items.Single().Track.Angles, Has.Length.EqualTo(4));
            }
        }
        finally
        {
            stream?.Dispose();
            if (loaded) Call("OnUnload");
            window?.Dispose();
            GLFWProvider.CheckForMainThread = previousCheck;
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", previousData);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", previousSettings);
            L.Language = language;
        }

        T Get<T>(string name) => (T)(typeof(EditorWindow).GetField(name, flags)?.GetValue(window) ??
            typeof(EditorWindow).GetProperty(name, flags)!.GetValue(window))!;
        void Call(string name, params object[] args)
        {
            try { typeof(EditorWindow).GetMethod(name, flags)!.Invoke(window, args); }
            catch (TargetInvocationException error)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
            }
        }
        void Frame() => Call("OnRenderFrame", new FrameEventArgs(1d / 60));
        void CheckGlass(string windowName)
        {
            var panel = ImGui.FindWindowByName(windowName);
            Assert.That(panel != null && panel->Active != 0, Is.True);
            Assert.That(panel->Flags & (int)ImGuiWindowFlags.ImGuiWindowFlags_NoBackground, Is.Not.Zero);
            uint id = panel->DockNode == null ? panel->ID : panel->DockNode->ID;
            Assert.That(Get<HashSet<uint>>("_glassBackdropWindows"), Does.Contain(id));
        }
        void Capture(string name)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var capture = stream!.CaptureAsync(cancel.Token).AsTask();
            Frame();
            var frame = capture.GetAwaiter().GetResult();
            using var image = Image.LoadPixelData<Rgba32>(frame.Data, frame.Width, frame.Height);
            string path = Path.Combine(directory, name);
            image.SaveAsPng(path);
            TestContext.AddTestAttachment(path);
            TestContext.WriteLine($"screenshot={path}");
        }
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
        void Send(EditorWindowInput input)
        {
            stream!.SendInputAsync(input, default).AsTask().GetAwaiter().GetResult();
            Frame();
        }
    }
}
