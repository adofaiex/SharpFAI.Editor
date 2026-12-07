using System.Globalization;
using System.Reflection;
using ImGui4NET;
using NUnit.Framework;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Remote;
using SharpFAI.Player.AudioOutput;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SharpFAI.Editor.Tests;

public sealed class GlassLayoutRestorationTests
{
    [TestCase(true, false, false), TestCase(false, true, false), TestCase(true, true, false), TestCase(true, false, true)]
    [Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public unsafe void RestartWithoutAChartRestoresTheSavedWorkspace(bool docked, bool floating, bool legacyMain)
    {
        string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GlassLayoutSmoke", Guid.NewGuid().ToString("N"));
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
            document.InsertTiles(0, [0, 0, 90, 90]);
            if (legacyMain)
                File.WriteAllText(Path.Combine(directory, "editor-imgui.ini"), """
                    [Window][settings]
                    Pos=0,0
                    Size=285,860
                    DockId=0x00000001,0

                    [Window][decorations]
                    Pos=0,0
                    Size=285,860
                    DockId=0x00000001,1

                    [Docking][Data]
                    DockSpace ID=0x12345678 Pos=0,0 Size=1440,860 Split=X
                      DockNode ID=0x00000001 Parent=0x12345678 SizeRef=285,860
                      DockNode ID=0x00000002 Parent=0x12345678 SizeRef=1151,860 CentralNode=1

                    ; SharpFAI panels=31
                    """);
            Start(document);
            if (legacyMain)
            {
                for (int i = 0; i < 5; i++) Frame();
                var settingsPanel = ImGui.FindWindowByName("###settings");
                Assert.That(settingsPanel->DockId, Is.Not.Zero, "The old main-editor layout must upgrade to the new workspace.");
                var root = settingsPanel->DockNode;
                while (root->ParentNode != null) root = root->ParentNode;
                Assert.That(root->ID, Is.EqualTo(GlassDockLayout.Id));
                AssertLeftPanelTabs();
            }
            Invoke("ResetGlassLayout", !floating);
            for (int i = 0; i < 5; i++) Frame();
            var preferences = typeof(EditorWindow).GetField("_glassPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!;
            preferences.SetValue(window, ((GlassWorkspacePreferences)preferences.GetValue(window)!) with { Docked = docked });
            uint settingsDock = ImGui.FindWindowByName("###settings")->DockId;
            ImGui.DockBuilderDockWindow("###inspector", settingsDock);
            ImGui.DockBuilderFinish(floating ? settingsDock : GlassDockLayout.Id);
            if (floating)
            {
                ImGui.DockBuilderSetNodePos(settingsDock, new ImVec2 { x = 54, y = 110 });
                ImGui.DockBuilderSetNodeSize(settingsDock, new ImVec2 { x = 360, y = 400 });
            }
            typeof(EditorWindow).GetField("_showDecorations", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, false);
            for (int i = 0; i < 4; i++) Frame();
            var settings = Snapshot("###settings");
            var footer = Snapshot("###palette");
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(settingsDock));
            Save("before-exit.png");
            Stop();

            Start(new EditorDocument());
            for (int i = 0; i < 5; i++) Frame();
            Assert.That(Snapshot("###settings"), Is.EqualTo(settings), "Restore saved settings geometry without opening a chart.");
            Assert.That(Snapshot("###palette"), Is.EqualTo(footer), "Restore the saved footer without waiting for a chart.");
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(settingsDock), "Retain the user's merged panel tabs.");
            Assert.That((bool)typeof(EditorWindow).GetField("_showDecorations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!, Is.False);
            for (int i = 0; i < 8; i++) Frame();
            Assert.That(Snapshot("###settings"), Is.EqualTo(settings), "Loading the empty startup scene must not overwrite restored geometry.");
            Save("empty-startup-restored.png");
            Stop();
            Start(new EditorDocument());
            for (int i = 0; i < 5; i++) Frame();
            Assert.That(Snapshot("###settings"), Is.EqualTo(settings), "Exiting without a chart must preserve the restored layout for the next launch.");
            Assert.That(Snapshot("###palette"), Is.EqualTo(footer));
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(settingsDock));

            // Both left-panel tabs must remain a single native dock group when
            // opening a file from the menu, after this frame's dockspace was drawn.
            typeof(EditorWindow).GetField("_showDecorations", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
            for (int i = 0; i < 3; i++) Frame();
            AssertOpeningAChartPreservesPanels("first-chart");
            AssertOpeningAChartPreservesPanels("second-chart");
        }
        finally
        {
            Stop();
            GLFWProvider.CheckForMainThread = checkThread;
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", previousData);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", previousSettings);
            L.Language = language;
        }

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

        void Invoke(string name, params object[] arguments)
        {
            var method = typeof(EditorWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            try { method.Invoke(window, arguments); }
            catch (TargetInvocationException error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); }
        }

        void Frame() => Invoke("OnRenderFrame", new FrameEventArgs(1d / 60));

        void AssertOpeningAChartPreservesPanels(string name)
        {
            var panels = new[] { "###settings", "###decorations", "###inspector", "###palette" };
            var before = panels.Select(Snapshot).ToArray();
            var chart = new EditorDocument();
            chart.InsertTiles(0, [0, 90, 180, 270]);
            string path = Path.Combine(directory, name + ".adofai");
            chart.Save(path, overwrite: false);
            ImGui.NewFrame();
            try
            {
                Invoke("BeginGlassFrame");
                Invoke("DrawCanvas");
                Invoke("UpdateGlassBackdrop");
                Invoke("DrawDockspace");
                Invoke("OpenLevelPath", path);
                Invoke("DrawSettings");
                Invoke("DrawDecorations");
                AssertLeftPanelTabs();
            }
            finally { ImGui.EndFrame(); }
            for (int i = 0; i < 5; i++) Frame();
            var current = typeof(EditorWindow).GetProperty("HasCurrentPlayback", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var pending = typeof(EditorWindow).GetField("_playbackFramePending", BindingFlags.Instance | BindingFlags.NonPublic)!;
            bool Ready() => (bool)current.GetValue(window)! && !(bool)pending.GetValue(window)!;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!Ready() && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(1);
                Frame();
            }
            Assert.That(Ready(), Is.True, "The opened chart must finish loading before its layout is verified.");
            AssertLeftPanelTabs();
            for (int i = 0; i < panels.Length; i++)
                Assert.That(Snapshot(panels[i]), Is.EqualTo(before[i]), "Opening a chart must preserve " + panels[i]);
            Save(name + "-layout.png");
        }

        void AssertLeftPanelTabs()
        {
            var settings = ImGui.FindWindowByName("###settings");
            var decorations = ImGui.FindWindowByName("###decorations");
            Assert.That(settings->DockId, Is.Not.Zero);
            Assert.That(decorations->DockId, Is.EqualTo(settings->DockId));
            Assert.That((nint)decorations->DockNode, Is.EqualTo((nint)settings->DockNode),
                "Settings and decorations must share the same live dock node.");
            Assert.That(settings->DockTabIsVisible && decorations->DockTabIsVisible, Is.False,
                "Inactive dock tabs must not draw overlapping panel content.");
        }

        (float X, float Y, float Width, float Height, uint Dock) Snapshot(string name)
        {
            var panel = ImGui.FindWindowByName(name);
            Assert.That(panel == null, Is.False, name);
            return (panel->Pos.x, panel->Pos.y, panel->Size.x, panel->Size.y, panel->DockId);
        }

        void Save(string name)
        {
            var field = typeof(EditorWindow).GetField("_windowStream", BindingFlags.Instance | BindingFlags.NonPublic)!;
            using var stream = ((EditorWindowStream)field.GetValue(window)!).TryOpen()!;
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
