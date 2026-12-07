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
using SharpFAI.Editor.Storage;
using SharpFAI.ModApi;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player;
using SharpFAI.Player.Engine;
using SharpFAI.Player.Engine.Play;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SharpFAI.Editor.Tests;

public sealed class GlassRenderingTests
{
    [Test, Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public unsafe void RealEditorRendersFloatingDockedAndZenLayoutsAndRestoresItsLayout()
    {
        string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GlassSmoke");
        Directory.CreateDirectory(directory);
        string? previousData = Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY");
        string? previousSettings = Environment.GetEnvironmentVariable("SHARPFAI_SETTINGS_FILE");
        bool checkThread = GLFWProvider.CheckForMainThread;
        var language = L.Language;
        EditorWindow? window = null;
        bool loaded = false;
        try
        {
            string profile = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            // Simulate a saved workspace from the previous floating-by-default version.
            File.WriteAllText(Path.Combine(profile, "glass-workspace.json"), "{\"Docked\":false}");
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", profile);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", null);
            GLFWProvider.CheckForMainThread = false;
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            PlaybackAudio.Configure(typeof(EditorWindow).Assembly, true);
            var document = new EditorDocument();
            document.InsertTiles(0, [0, 0, 0, 0, 30, 30, 0, -30, 0, 0]);
            window = Create(document);
            window.MakeCurrent();
            Invoke("OnLoad");
            loaded = true;
            Rgba32 initialLoading = Save("initial-loading.png");
            Assert.That(Get<bool>("_playbackFrameAvailable"), Is.False, "The first loading frame must not require a completed scene.");
            Assert.That(initialLoading.R + initialLoading.G + initialLoading.B, Is.GreaterThan(0),
                "Initial loading should show the themed loading surface instead of a black canvas.");
            var timeout = DateTime.UtcNow.AddSeconds(30);
            do
            {
                Frame();
                if (Get<bool>("HasCurrentPlayback")) break;
                Thread.Sleep(10);
            } while (DateTime.UtcNow < timeout);
            Assert.That(Get<bool>("HasCurrentPlayback"), Is.True, "Real chart rendering must finish loading.");
            for (int i = 0; i < 4; i++) Frame();
            Assert.That(Get<GlassWorkspacePreferences>("_glassPreferences").Docked, Is.True);
            Assert.That(Get<GlassWorkspacePreferences>("_glassPreferences").LayoutRevision,
                Is.EqualTo(GlassWorkspacePreferences.CurrentLayoutRevision));
            Assert.That(new GlassWorkspaceStore(Path.Combine(profile, "glass-workspace.json")).Load().Docked, Is.True);
            foreach (string panel in new[] { "###settings", "###decorations", "###inspector", "###palette" })
            {
                Assert.That(ImGui.FindWindowByName(panel)->DockId, Is.Not.Zero, panel + " must start docked.");
                Assert.That(ImGui.FindWindowByName(panel)->Flags & (int)ImGuiWindowFlags.ImGuiWindowFlags_NoBackground,
                    Is.Not.Zero, "Native square backgrounds must not cover rounded glass panels.");
            }
            Assert.That(ImGui.GetStyle()->DockingSeparatorSize, Is.EqualTo(4));
            Assert.That(ImGui.GetStyle()->WindowRounding, Is.EqualTo(14), "Thinner dividers must retain the glass corner radius.");
            AssertManualTouchRespectsUi();
            Save("default-docked.png");
            Invoke("ResetGlassLayout", false);
            for (int i = 0; i < 4; i++) Frame();
            AssertHeaderAndToolbarFit();
            Save("floating.png");
            Assert.That(ImGui.FindWindowByName("###canvas")->Size.x, Is.EqualTo(window.ClientSize.X));
            Assert.That(ImGui.FindWindowByName("###canvas")->DockId, Is.Zero);
            Assert.That(Get<GlassBackdropRenderer>("_glassBackdrop").Texture, Is.Not.Zero);
            Assert.That(Get<GlassWorkspacePreferences>("_glassPreferences").Blur, Is.Zero);
            Assert.That(Get<GlassBackdropRenderer>("_glassBackdrop").Texture, Is.EqualTo(Get<int>("_playbackTexture")),
                "The default appearance should not run a blur pass.");
            var appearance = Get<GlassWorkspacePreferences>("_glassPreferences");
            Set("_glassPreferences", appearance with { Blur = 18 });
            Frame();
            Assert.That(Get<GlassBackdropRenderer>("_glassBackdrop").Texture, Is.Not.EqualTo(Get<int>("_playbackTexture")),
                "Blur must still be available when explicitly enabled.");
            Set("_glassPreferences", appearance);
            Frame();
            AssertTransportAndTimelineRangeControlsHaveDifferentIds();
            AssertTransportFitsWithMobileFont();
            AssertSettingsFitWithMobileFont();
            window.ClientSize = new(960, 620);
            for (int i = 0; i < 4; i++) Frame();
            AssertPanelFits("###inspector");
            AssertPanelFits("###palette");
            AssertHeaderAndToolbarFit();
            Save("compact.png");
            Invoke("ApplyUiScale", 2f);
            for (int i = 0; i < 4; i++) Frame();
            AssertPanelFits("###glass-menu");
            AssertPanelFits("###inspector");
            AssertHeaderAndToolbarFit();
            Assert.That(Get<bool>("_glassCompactMenu"), Is.True, "Large UI text should use the single Menu entry.");
            Save("scaled.png");
            AssertCompactViewOptionsWork();
            L.Language = CultureInfo.GetCultureInfo("en");
            for (int i = 0; i < 3; i++) Frame();
            AssertHeaderAndToolbarFit();
            Save("scaled-en.png");
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            Invoke("ApplyUiScale", 1f);
            window.ClientSize = new(1440, 860);
            for (int i = 0; i < 4; i++) Frame();
            DragInspectorIntoSettings();
            Save("merged.png");

            Invoke("ResetGlassLayout", true);
            for (int i = 0; i < 4; i++) Frame();
            var inspector = ImGui.FindWindowByName("###inspector");
            Assert.That(inspector->DockId, Is.Not.Zero);
            uint inspectorDock = inspector->DockId;
            AssertHeaderAndToolbarFit();
            Save("docked.png");
            // Move a real window to the settings tab group using the same native docking builder.
            uint settingsDock = ImGui.FindWindowByName("###settings")->DockId;
            ImGui.DockBuilderDockWindow("###inspector", settingsDock);
            ImGui.DockBuilderFinish(GlassDockLayout.Id);
            for (int i = 0; i < 3; i++) Frame();
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(settingsDock));
            Invoke("SaveEditorLayout");
            Invoke("SaveGlassWorkspace");
            string data = Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY")!;
            Assert.That(File.ReadAllText(Path.Combine(data, "editor-imgui.ini")), Does.Contain("[Docking][Data]"));

            Invoke("SetCanvasOnly", true);
            for (int i = 0; i < 3; i++) Frame();
            Save("zen.png");
            var exit = ImGui.FindWindowByName("###glass-zen-exit");
            Assert.That(exit->Active, Is.Not.Zero);
            Assert.That((exit->Flags & (int)ImGuiWindowFlags.ImGuiWindowFlags_NoBackground) != 0, Is.True,
                "The exit button must not retain an opaque window backdrop.");
            byte maximumAlpha = 0;
            for (int i = 0; i < exit->DrawList->VtxBuffer.Size; i++)
                maximumAlpha = Math.Max(maximumAlpha, (byte)(exit->DrawList->VtxBuffer.Data[i].col >> 24));
            Assert.That(maximumAlpha, Is.InRange(25, 26), "Both button fill and label should render at 10% opacity.");
            Invoke("SetCanvasOnly", false);
            for (int i = 0; i < 3; i++) Frame();
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(settingsDock));

            // Exercise the public input route without OS-wide mouse or keyboard injection.
            using (var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!)
            {
                stream.SendInputAsync(new(EditorWindowInputKind.Key) { KeyCode = "KeyH", Down = true }, default).AsTask().GetAwaiter().GetResult();
                Frame();
                stream.SendInputAsync(new(EditorWindowInputKind.Key) { KeyCode = "KeyH", Down = false }, default).AsTask().GetAwaiter().GetResult();
                Frame();
                Assert.That(Get<bool>("_canvasOnly"), Is.True, "H should enter No-UI mode through the real input route.");
            }
            Invoke("SetCanvasOnly", false);
            Frame();
            // The main editor retains Tab for chart authoring after the UI migration.
            // A midspin is valid after floor 1, but is forbidden on the initial floor.
            Invoke("SelectFloor", 1, false);
            int floorsBeforeTab = document.LastFloor;
            using (var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!)
            {
                stream.SendInputAsync(new(EditorWindowInputKind.Key) { KeyCode = "Tab", Down = true }, default).AsTask().GetAwaiter().GetResult();
                Frame();
                stream.SendInputAsync(new(EditorWindowInputKind.Key) { KeyCode = "Tab", Down = false }, default).AsTask().GetAwaiter().GetResult();
                Frame();
            }
            Assert.That(Get<bool>("_canvasOnly"), Is.False, "Tab must keep its original chart-authoring action.");
            Assert.That(document.LastFloor, Is.EqualTo(floorsBeforeTab + 1), "Tab should insert a midspin through the real input route.");
            WaitForCompleteFrame();
            AssertLoadingKeepsTheLastCompleteFrame();
            AssertBranchChartImportAndExport();
            AssertManualJudgmentsFitBelowTheMeter();
            Invoke("OnUnload");
            loaded = false;
            window.Dispose();
            window = Create(document);
            window.MakeCurrent();
            Invoke("OnLoad");
            loaded = true;
            for (int i = 0; i < 5; i++) Frame();
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(settingsDock), "Restart must restore the user's tab merge.");
            Assert.That(inspectorDock, Is.Not.EqualTo(settingsDock));
            Assert.That(GL.GetError(), Is.EqualTo(ErrorCode.NoError));
        }
        finally
        {
            if (loaded) Invoke("OnUnload");
            window?.Dispose();
            GLFWProvider.CheckForMainThread = checkThread;
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", previousData);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", previousSettings);
            L.Language = language;
        }

        static EditorWindow Create(EditorDocument document) => new(new NativeWindowSettings
        {
            ClientSize = new(1440, 860), StartVisible = false, StartFocused = false,
            APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
        }, new EditorCatalog(null), document, "zh-Hans") { DisableMods = true };

        void Invoke(string name, params object[] arguments)
        {
            var method = typeof(EditorWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            try { method.Invoke(window, arguments); }
            catch (TargetInvocationException error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); }
        }

        T Get<T>(string name)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            return (T)(typeof(EditorWindow).GetField(name, flags)?.GetValue(window) ??
                typeof(EditorWindow).GetProperty(name, flags)!.GetValue(window))!;
        }

        void Set(string name, object value)
            => typeof(EditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

        void Frame() => Invoke("OnRenderFrame", new FrameEventArgs(1d / 60));

        void AssertManualJudgmentsFitBelowTheMeter()
        {
            var renderer = Get<LevelRenderer>("_playback");
            var mode = typeof(EditorWindow).GetNestedType("PlaybackView", BindingFlags.NonPublic)!;
            Set("_playbackView", Enum.Parse(mode, "Manual"));
            Set("_noFail", true);
            renderer.SetManualPlay(true);
            renderer.PlaySession.NoFail = true;
            renderer.Restart();
            renderer.Play();
            for (int i = 0; i < 3; i++) Frame();
            foreach (HitMargin margin in Enum.GetValues<HitMargin>())
                for (int i = 0; i <= (int)margin; i++) renderer.PlaySession.Stats.Record(margin);
            Assert.That(renderer.PlaySession.IsTracking, Is.True);
            Save("manual-judgments.png");
            window!.ClientSize = new(960, 620);
            for (int i = 0; i < 3; i++) Frame();
            Save("manual-judgments-compact.png");
            L.Language = CultureInfo.GetCultureInfo("en");
            Save("manual-judgments-en.png");
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            window.ClientSize = new(1440, 860);
            Invoke("ReturnToEdit", false);
            for (int i = 0; i < 3; i++) Frame();
        }

        void AssertBranchChartImportAndExport()
        {
            EditorDocument document = Get<EditorDocument>("_document");
            string source = Path.Combine(directory, "import-source.adofai");
            EditorFileStorage.WriteChart(source, BranchCompositionTests.MainChart(), overwrite: true);
            string original = File.ReadAllText(source);
            Invoke("ImportBranchPath", document, 1, source);
            Assert.That(document.Branches, Has.Count.EqualTo(1));
            EditorDocument branch = Get<EditorDocument>("_branchEditor");
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!Get<bool>("_branchFrameAvailable") && DateTime.UtcNow < deadline)
            {
                Frame();
                Thread.Sleep(10);
            }
            Assert.That(Get<bool>("_branchFrameAvailable"), Is.True);
            for (int i = 0; i < 20; i++) Frame();
            Assert.That(ImGui.FindWindowByName("###branches")->Active, Is.Not.Zero);
            Assert.That(ImGui.FindWindowByName("###branches")->Size.x, Is.GreaterThan(300),
                "The branch list needs a usable initial size for its import/export actions.");
            Assert.That(ImGui.FindWindowByName("###branch-canvas")->Active, Is.Not.Zero);
            Save("branch-import.png");
            branch.InsertTiles(1, [45]);
            string id = document.Branches[0].Id;
            var draft = document.BuildBranchRootForExport(id, new(id, branch));
            string output = Path.Combine(directory, "branch-export-" + Guid.NewGuid().ToString("N") + ".adofai");
            Invoke("WriteBranchExport", draft, document.PlaybackPath, output);
            Assert.That(new EditorDocument(output).LastFloor, Is.EqualTo(branch.LastFloor));
            Assert.That(branch.Modified, Is.True, "Export must retain the unsaved branch draft.");
            Assert.That(File.ReadAllText(source), Is.EqualTo(original));
            Assert.That(Get<string>("_branchFileStatus"), Does.Contain(output));
            Invoke("CloseBranchSession");
            document.RemoveBranch(id);
            Set("_showBranches", false);
            for (int i = 0; i < 5; i++) Frame();
            Assert.That(GL.GetError(), Is.EqualTo(ErrorCode.NoError));
        }

        void AssertLoadingKeepsTheLastCompleteFrame()
        {
            EditorDocument original = Get<EditorDocument>("_document");
            int width = Get<int>("_playbackWidth"), height = Get<int>("_playbackHeight");
            byte[] previous = ReadPlaybackPixels();
            int center = ((height - 1 - height / 2) * width + width / 2) * 3;
            Rgba32 expected = new(previous[center], previous[center + 1], previous[center + 2]);
            var next = new EditorDocument();
            next.InsertTiles(0, [0, 0, 0, 0, 90, 90, 90, 90, 180, 180]);
            Invoke("SetDocument", next, null!);
            Assert.That(Get<bool>("_playbackFrameAvailable"), Is.True, "Switching documents must retain the complete presentation frame.");
            Rgba32 duringLoad = Save("loading-retained.png");
            Assert.That(Get<bool>("HasCurrentPlayback"), Is.False, "Exercise a real pending document load before it is accepted.");
            Assert.That(ReadPlaybackPixels(), Is.EqualTo(previous), "Loading must not clear or overwrite the old texture.");
            Assert.That(duringLoad, Is.EqualTo(expected), "The old scene must actually be presented on the canvas during loading.");

            // The renderer may still be staging after a viewport resize. Verify that
            // allocating a new render target also carries the complete old frame over.
            Invoke("EnsurePlaybackTarget", width - 120, height - 80);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            Assert.That(Get<bool>("_playbackFrameAvailable"), Is.True);
            byte[] resized = ReadPlaybackPixels();
            int resizedWidth = Get<int>("_playbackWidth"), resizedHeight = Get<int>("_playbackHeight");
            int resizedCenter = ((resizedHeight - 1 - resizedHeight / 2) * resizedWidth + resizedWidth / 2) * 3;
            for (int channel = 0; channel < 3; channel++)
                Assert.That(resized[resizedCenter + channel], Is.EqualTo(previous[center + channel]).Within(2),
                    "A resized pending frame must preserve the old scene, not uninitialized texture contents.");
            Invoke("EnsurePlaybackTarget", width, height);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            WaitForCompleteFrame();
            Save("loaded-after-switch.png");
            Assert.That(ReadPlaybackPixels().AsSpan().SequenceEqual(previous), Is.False,
                "The retained frame must be replaced once the next document has rendered.");

            Invoke("SetDocument", original, null!);
            Assert.That(Get<bool>("_playbackFrameAvailable"), Is.True);
            WaitForCompleteFrame();
        }

        void WaitForCompleteFrame()
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            do
            {
                Frame();
                if (Get<bool>("HasCurrentPlayback") && !Get<bool>("_playbackFramePending")) return;
                Thread.Sleep(1);
            } while (DateTime.UtcNow < deadline);
            Assert.Fail("The new document should replace the retained frame after rendering finishes.");
        }

        byte[] ReadPlaybackPixels()
        {
            int texture = GL.GetInteger(GetPName.TextureBinding2D);
            int alignment = GL.GetInteger(GetPName.PackAlignment);
            int buffer = GL.GetInteger(GetPName.PixelPackBufferBinding);
            try
            {
                GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
                GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
                GL.BindTexture(TextureTarget.Texture2D, Get<int>("_playbackTexture"));
                byte[] pixels = new byte[Get<int>("_playbackWidth") * Get<int>("_playbackHeight") * 3];
                GL.GetTexImage(TextureTarget.Texture2D, 0, OpenTK.Graphics.OpenGL4.PixelFormat.Rgb, PixelType.UnsignedByte, pixels);
                return pixels;
            }
            finally
            {
                GL.BindTexture(TextureTarget.Texture2D, texture);
                GL.PixelStore(PixelStoreParameter.PackAlignment, alignment);
                GL.BindBuffer(BufferTarget.PixelPackBuffer, buffer);
            }
        }

        void AssertTransportAndTimelineRangeControlsHaveDifferentIds()
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowSize(new ImVec2 { x = 420, y = 400 }, (int)ImGuiCond.ImGuiCond_Always);
            bool open = true;
            ImGui.Begin("Range control ID regression", ref open, (int)ImGuiWindowFlags.ImGuiWindowFlags_NoSavedSettings);
            ImGui.PushID("glass-transport");
            uint transportId = ImGui.GetID("A–B");
            ImGui.PopID();
            float bottom = ImGui.GetCursorScreenPos().y + 300;
            Invoke("DrawGlassPlaybackColumn", bottom);
            Assert.That(ImGuiStorage.GetFloat(ImGui.GetStateStorage(), transportId ^ 0xA57D4291, float.NaN),
                Is.GreaterThanOrEqualTo(0), "The transport A–B action must render in its own ID scope.");
            Assert.That(ImGui.GetItemRectMax().y, Is.LessThanOrEqualTo(bottom + 1),
                "The two BPM readouts must fit below the transport controls.");
            ImGui.Button("A–B", default);
            uint timelineId = ImGui.GetItemID();
            Assert.That(transportId, Is.Not.Zero);
            Assert.That(transportId, Is.Not.EqualTo(timelineId), "Transport loop and timeline range must not share an ImGui ID.");
            ImGui.End();
            ImGui.EndFrame();
            Frame();
        }

        void AssertManualTouchRespectsUi()
        {
            foreach (string name in new[] { "###glass-menu", "###settings", "###inspector", "###palette" })
            {
                var panel = ImGui.FindWindowByName(name);
                Assert.That((bool)typeof(EditorWindow).GetMethod("PlaybackCanvasReceivesPoint", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [panel->Pos.x + panel->Size.x * .5f, panel->Pos.y + panel->Size.y * .5f])!, Is.False,
                    "Touching " + name + " must operate its UI instead of producing a gameplay hit.");
            }
            var center = ImGui.DockBuilderGetNode(GlassDockLayout.Id)->CentralNode;
            Assert.That((bool)typeof(EditorWindow).GetMethod("PlaybackCanvasReceivesPoint", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [center->Pos.x + center->Size.x * .5f, center->Pos.y + center->Size.y * .5f])!, Is.True,
                "The exposed playback canvas must still accept manual touches.");
        }

        void AssertTransportFitsWithMobileFont()
        {
            float previousScale = ImGui.GetStyle()->FontScaleMain;
            var previousSize = window!.ClientSize;
            try
            {
                window.ClientSize = new(2400, 1080);
                ImGui.GetStyle()->FontScaleMain = 39f / 15f;
                for (int i = 0; i < 4; i++) Frame();
                ImGui.NewFrame();
                var panel = ImGui.FindWindowByName("###palette");
                var table = ImGui.TableFindByID(ImGui.ImHashStr("##event-footer", 0, panel->ID));
                Assert.That(table == null, Is.False);
                float width = table->Columns_Data[0].WidthGiven;
                float toggleWidth = Math.Max(
                    ImGui.CalcTextSize(L.T("Manual")).x,
                    ImGui.CalcTextSize(L.T("NoFail")).x) + 2 * ImGui.GetStyle()->FramePadding.x;
                Assert.That(width, Is.GreaterThanOrEqualTo(2 * toggleWidth + ImGui.GetStyle()->ItemSpacing.x - 1),
                    "Both transport toggles must fit side by side with the phone's 39px font.");
                var tempo = Get<LevelRenderer>("_playback").CurrentFloorTempo;
                foreach (string text in new[]
                {
                    L.F("PlaybackCurrentBpm", tempo is { } current ? current.Authored : "—"),
                    L.F("PlaybackEffectiveBpm", tempo?.Effective is double effective ? effective : "—"),
                })
                    Assert.That(width, Is.GreaterThanOrEqualTo(
                        ImGui.CalcTextSize(text).x + 2 * ImGui.GetStyle()->FramePadding.x - 1),
                        "The transport column must not clip its BPM readouts.");
                ImGui.EndFrame();
                Save("mobile-transport.png");
            }
            finally
            {
                ImGui.GetStyle()->FontScaleMain = previousScale;
                window.ClientSize = previousSize;
                for (int i = 0; i < 4; i++) Frame();
            }
        }

        void AssertSettingsFitWithMobileFont()
        {
            float previousScale = ImGui.GetStyle()->FontScaleMain;
            int previousFlags = ImGui.GetIO()->ConfigFlags;
            var previousSize = window!.ClientSize;
            var settings = Get<ApplicationSettingsWindow>("_settingsWindow");
            var pageField = typeof(ApplicationSettingsWindow).GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!;
            try
            {
                settings.Open(Get<ApplicationSettings>("_applicationSettings"));
                for (int i = 0; i < 3; i++) Frame();
                var popup = ImGui.FindWindowByName("###application-settings");
                Assert.That(popup->Size.x, Is.EqualTo(820).Within(1), "Keep the desktop settings width.");
                Assert.That(popup->Size.y, Is.EqualTo(530).Within(1), "Keep the desktop settings height.");
                CloseSettings();

                window.ClientSize = new(2400, 1080);
                ImGui.GetIO()->ConfigFlags |= (int)ImGuiConfigFlags.ImGuiConfigFlags_IsTouchScreen;
                foreach (float fontSize in new[] { 39f, 78f })
                {
                    ImGui.GetStyle()->FontScaleMain = fontSize / 15f;
                    settings.Open(Get<ApplicationSettings>("_applicationSettings"));
                    foreach (object page in Enum.GetValues(pageField.FieldType))
                    {
                        pageField.SetValue(settings, page);
                        for (int i = 0; i < 3; i++) Frame();
                        popup = ImGui.FindWindowByName("###application-settings");
                        AssertPanelFits("###application-settings");
                        var viewport = ImGui.GetMainViewport();
                        Assert.That(popup->Size.x, Is.EqualTo(viewport->WorkSize.x * .94f).Within(1));
                        Assert.That(popup->Size.y, Is.EqualTo(viewport->WorkSize.y * .92f).Within(1));
                        Assert.That(popup->ScrollMax.y, Is.Zero,
                            "Settings pages must scroll inside their child; keep the footer visible.");
                        if (fontSize == 39f)
                            Save($"mobile-settings-{page}.png");
                    }
                    // Exercise the real Cancel button at the bottom of the enlarged popup.
                    float scale = fontSize / 15f;
                    float right = popup->Pos.x + popup->Size.x - popup->WindowPadding.x;
                    float x = right - 1.5f * 90f * scale - 9f * scale;
                    float y = popup->DC.CursorMaxPos.y - (fontSize + 12f * scale) * .5f;
                    using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
                    stream.SendInputAsync(new(EditorWindowInputKind.Move,
                        X: x / window.ClientSize.X, Y: y / window.ClientSize.Y), default).AsTask().GetAwaiter().GetResult();
                    Frame();
                    stream.SendInputAsync(new(EditorWindowInputKind.Button,
                        X: x / window.ClientSize.X, Y: y / window.ClientSize.Y, Down: true), default).AsTask().GetAwaiter().GetResult();
                    Frame();
                    stream.SendInputAsync(new(EditorWindowInputKind.Button,
                        X: x / window.ClientSize.X, Y: y / window.ClientSize.Y, Down: false), default).AsTask().GetAwaiter().GetResult();
                    Frame();
                    Assert.That(settings.IsOpen, Is.False, "The mobile footer Cancel button must remain clickable.");
                }
            }
            finally
            {
                if (settings.IsOpen) CloseSettings();
                ImGui.GetStyle()->FontScaleMain = previousScale;
                ImGui.GetIO()->ConfigFlags = previousFlags;
                window.ClientSize = previousSize;
                for (int i = 0; i < 4; i++) Frame();
            }

            void CloseSettings()
            {
                using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
                stream.SendInputAsync(new(EditorWindowInputKind.Key) { KeyCode = "Escape", Down = true }, default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
                stream.SendInputAsync(new(EditorWindowInputKind.Key) { KeyCode = "Escape", Down = false }, default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
            }
        }

        void AssertPanelFits(string name)
        {
            var panel = ImGui.FindWindowByName(name);
            Assert.That(panel->Pos.x, Is.GreaterThanOrEqualTo(0));
            Assert.That(panel->Pos.y, Is.GreaterThanOrEqualTo(0));
            Assert.That(panel->Pos.x + panel->Size.x, Is.LessThanOrEqualTo(window!.ClientSize.X + 1));
            Assert.That(panel->Pos.y + panel->Size.y, Is.LessThanOrEqualTo(window.ClientSize.Y + 1));
        }

        void AssertHeaderAndToolbarFit()
        {
            AssertPanelFits("###glass-menu");
            float scale = Get<float>("_uiScale");
            var header = ImGui.FindWindowByName("###glass-menu");
            Assert.That(header->Size.y, Is.EqualTo(38 * scale).Within(1), "The menu and view tools must share one compact row.");
            Assert.That(header->MenuBarHeight, Is.LessThanOrEqualTo(header->Size.y + 1), "Menu fonts must not be scaled twice.");
            float rowHeight = header->FontRefSize + 8 * scale;
            float topPadding = header->DC.MenuBarOffset.y;
            float bottomPadding = header->Size.y - topPadding - rowHeight;
            Assert.That(topPadding, Is.EqualTo(bottomPadding).Within(1), "Menu controls must have equal top and bottom padding.");
            Assert.That(Get<float>("_glassControlsWidth"), Is.LessThan(header->Size.x * .5f - 60 * scale),
                "Right-aligned tools must leave the middle clear for the centered chart name.");
            var oldToolbar = ImGui.FindWindowByName("###glass-controls");
            Assert.That(oldToolbar == null || oldToolbar->Active == 0, Is.True, "View tools must no longer use a separate window.");
        }

        void AssertCompactViewOptionsWork()
        {
            var header = ImGui.FindWindowByName("###glass-menu");
            void Click(float x, float y)
            {
                using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
                stream.SendInputAsync(new(EditorWindowInputKind.Move, X: x / window!.ClientSize.X, Y: y / window.ClientSize.Y), default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
                stream.SendInputAsync(new(EditorWindowInputKind.Button, X: x / window.ClientSize.X, Y: y / window.ClientSize.Y, Down: true), default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
                stream.SendInputAsync(new(EditorWindowInputKind.Button, X: x / window.ClientSize.X, Y: y / window.ClientSize.Y, Down: false), default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
            }
            Click(header->Pos.x + header->Size.x - header->WindowPadding.x - Get<float>("_glassControlsWidth") * .5f,
                header->Pos.y + header->MenuBarHeight * .5f);
            Frame();
            var popups = ImGui.GetCurrentContext()->OpenPopupStack;
            Assert.That(popups.Size, Is.GreaterThan(0), "More must expose the collapsed canvas controls.");
            var popup = popups.Data[popups.Size - 1].Window;
            Assert.That(popup == null, Is.False);
            Save("view-options.png");
            // The first option after Preview is the direction guide. Exercise its real checkbox.
            bool directions = Get<bool>("_directionGuide");
            float rowHeight = header->FontRefSize + 8 * Get<float>("_uiScale");
            Click(popup->Pos.x + popup->WindowPadding.x + rowHeight * .5f,
                popup->DC.CursorStartPos.y + rowHeight * 1.5f + 6 * Get<float>("_uiScale"));
            Assert.That(Get<bool>("_directionGuide"), Is.Not.EqualTo(directions));
            Set("_directionGuide", directions);
            Click(window!.ClientSize.X - 5, window.ClientSize.Y - 5);
            Frame();
            Click(header->Pos.x + 40 * Get<float>("_uiScale"), header->Pos.y + header->MenuBarHeight * .5f);
            Assert.That(ImGui.GetCurrentContext()->OpenPopupStack.Size, Is.GreaterThan(0), "The collapsed main menu must remain accessible.");
            Save("main-menu.png");
            Click(window.ClientSize.X - 5, window.ClientSize.Y - 5);
            Frame();
        }

        void DragInspectorIntoSettings()
        {
            var source = ImGui.FindWindowByName("###inspector");
            var target = ImGui.FindWindowByName("###settings");
            uint targetId = target->DockId;
            float sourceX = source->Pos.x + 65;
            float sourceY = source->Pos.y + source->TitleBarHeight * .5f;
            float targetX = target->Pos.x + target->Size.x * .5f;
            float targetY = target->Pos.y + target->Size.y * .5f;
            using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            void Send(EditorWindowInputKind kind, float x, float y, bool down = false)
            {
                stream.SendInputAsync(new(kind, X: x / window!.ClientSize.X, Y: y / window.ClientSize.Y, Down: down), default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
            }
            Send(EditorWindowInputKind.Move, sourceX, sourceY);
            Send(EditorWindowInputKind.Button, sourceX, sourceY, true);
            Send(EditorWindowInputKind.Move, sourceX - 40, sourceY + 20);
            Send(EditorWindowInputKind.Move, targetX, targetY);
            Frame();
            Frame();
            Send(EditorWindowInputKind.Button, targetX, targetY, false);
            for (int i = 0; i < 3; i++) Frame();
            Assert.That(ImGui.FindWindowByName("###inspector")->DockId, Is.EqualTo(targetId),
                "Dragging the inspector title onto Settings must merge native dock tabs.");
        }

        Rgba32 Save(string name)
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
            return image[frame.Width / 2, frame.Height / 2];
        }
    }
}
