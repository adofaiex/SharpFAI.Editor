using System.Runtime.InteropServices;
using ImGui4NET;
using NUnit.Framework;
using SharpFAI.Editor.Presentation;

namespace SharpFAI.Editor.Tests;

public sealed class GlassWorkspaceTests
{
    [TestCase(960, 620, 1), TestCase(1440, 860, 1), TestCase(1920, 1080, 1.5f), TestCase(960, 620, 2)]
    public void PresetsKeepPanelsInsideTheWorkspace(float width, float height, float scale)
    {
        var bounds = new GlassWorkspaceBounds(width, height, scale);
        Assert.Multiple(() =>
        {
            Assert.That(bounds.LeftWidth + bounds.RightWidth, Is.LessThan(bounds.ContentWidth));
            Assert.That(bounds.SideHeight + bounds.FooterHeight + bounds.Gap, Is.EqualTo(bounds.ContentHeight).Within(.01));
            Assert.That(bounds.ContentTop + bounds.ContentHeight + bounds.Margin, Is.EqualTo(height).Within(.01));
            Assert.That(bounds.HeaderHeight, Is.GreaterThan(0));
            Assert.That(bounds.ContentTop, Is.EqualTo(62 * scale), "Narrow windows must not grow extra header rows.");
        });
    }

    [Test]
    public void WorkspacePreferencesRoundTripAndCorruptDataFallsBack()
    {
        string directory = Path.Combine(Path.GetTempPath(), "sharpfai-glass-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(directory, "workspace.json");
            var store = new GlassWorkspaceStore(path);
            Assert.That(store.Load(), Is.EqualTo(new GlassWorkspacePreferences()));
            Assert.That(store.Load().Blur, Is.Zero, "New workspaces should start without blur.");
            Assert.That(store.Load().Docked, Is.True, "All default panels should start docked.");
            var preferences = new GlassWorkspacePreferences { Opacity = .4f, Blur = 12, Docked = false, LockLayout = true,
                DimDuringPlayback = false, WindowedCanvas = true, CanvasMaximized = true,
                LayoutRevision = GlassWorkspacePreferences.CurrentLayoutRevision };
            store.Save(preferences);
            Assert.That(store.Load(), Is.EqualTo(preferences));
            File.WriteAllText(path, "{broken");
            Assert.That(store.Load(), Is.EqualTo(new GlassWorkspacePreferences()));
            File.WriteAllText(path, "{\"Opacity\":200,\"Blur\":-50}");
            Assert.That(store.Load().Opacity, Is.EqualTo(.95f));
            Assert.That(store.Load().Blur, Is.Zero);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Test]
    public void NonFinitePreferencesCannotReachTheRenderer()
    {
        var preferences = new GlassWorkspacePreferences { Opacity = float.NaN, Blur = float.PositiveInfinity }.Normalize();
        Assert.That(preferences.Opacity, Is.EqualTo(.62f));
        Assert.That(preferences.Blur, Is.Zero);
    }

    [Test]
    public void MainCanvasDefaultsToTheBackgroundAndOnlyWindowedModeAllowsCentralDocking()
    {
        Assert.That(new GlassWorkspacePreferences().WindowedCanvas, Is.False);
        Assert.That(new GlassWorkspacePreferences().CanvasMaximized, Is.False);
        var invalid = new GlassWorkspacePreferences { CanvasMaximized = true }.Normalize();
        Assert.That(invalid.CanvasMaximized, Is.False);
        var noCentralDocking = ImGuiDockNodeFlags.ImGuiDockNodeFlags_NoDockingInCentralNode;
        Assert.That(GlassDockLayout.CanvasFlags(false) & noCentralDocking, Is.EqualTo(noCentralDocking));
        Assert.That((int)(GlassDockLayout.CanvasFlags(true) & noCentralDocking), Is.Zero);
    }

    [TestCase(false), TestCase(true), NonParallelizable]
    public unsafe void NativeDockingPresetsKeepTheCanvasClearAndSupportReparenting(bool docked)
    {
        var context = ImGui.CreateContext();
        try
        {
            ImGuiIO* io = ImGui.GetIO();
            io->IniFilename = null;
            io->DisplaySize = Point(1440, 860);
            io->DeltaTime = 1f / 60;
            io->BackendFlags |= (int)ImGuiBackendFlags.ImGuiBackendFlags_RendererHasTextures;
            io->ConfigFlags |= (int)ImGuiConfigFlags.ImGuiConfigFlags_DockingEnable;
            ImGui.NewFrame();
            var slots = GlassDockLayout.Build(new(1440, 860, 1), default, docked,
                "Settings###settings", "Decorations###decorations", "Inspector###inspector", "Timeline###palette");
            Submit();
            ImGui.EndFrame();
            ImGui.NewFrame();
            Submit();
            var settings = ImGui.FindWindowSettingsByID(ImGui.ImHashStr("###settings", 0, 0));
            var decorations = ImGui.FindWindowSettingsByID(ImGui.ImHashStr("###decorations", 0, 0));
            Assert.That(settings == null || decorations == null, Is.False);
            Assert.That(settings->DockId, Is.EqualTo(slots.Left));
            Assert.That(decorations->DockId, Is.EqualTo(slots.Left));
            var root = ImGui.DockBuilderGetNode(GlassDockLayout.Id);
            Assert.That(root->CentralNode == null, Is.False);
            Assert.That(root->CentralNode->ID, Is.EqualTo(slots.Center));
            Assert.That(slots.Center, Is.Not.EqualTo(slots.Left));
            Assert.That(slots.Footer != 0, Is.EqualTo(docked));
            if (docked)
            {
                ImGui.DockBuilderDockWindow("Inspector###inspector", slots.Left);
                ImGui.DockBuilderFinish(GlassDockLayout.Id);
                var inspector = ImGui.FindWindowByName("Inspector###inspector");
                Assert.That(inspector->DockId, Is.EqualTo(slots.Left), "Native docking must support merging panel tabs.");
            }
            ImGui.EndFrame();
            nuint length;
            string saved = Marshal.PtrToStringUTF8((nint)ImGui.SaveIniSettingsToMemory(&length), checked((int)length))!;
            Assert.That(saved, Does.Contain("[Docking][Data]"));
            ImGui.DockBuilderRemoveNode(GlassDockLayout.Id);
            ImGui.DockBuilderRemoveNode(GlassDockLayout.FloatingLeftId);
            ImGui.LoadIniSettingsFromMemory(saved, 0);
            ImGui.NewFrame();
            Submit();
            ImGui.EndFrame();
            Assert.That(ImGui.DockBuilderGetNode(slots.Left) == null, Is.False, "Native docking layout must reload.");
            Assert.That(ImGui.DockBuilderGetNode(slots.Left)->Size.x, Is.GreaterThan(0));

            void Submit()
            {
                ImGui.SetNextWindowPos(default, (int)ImGuiCond.ImGuiCond_Always, default);
                ImGui.SetNextWindowSize(Point(1440, 860), (int)ImGuiCond.ImGuiCond_Always);
                bool open = true;
                ImGui.Begin("Dock host", ref open, (int)(ImGuiWindowFlags.ImGuiWindowFlags_NoDecoration |
                    ImGuiWindowFlags.ImGuiWindowFlags_NoDocking));
                ImGui.DockSpace(GlassDockLayout.Id, default, (int)GlassDockLayout.Flags, null);
                ImGui.End();
                foreach (string title in new[] { "Settings###settings", "Decorations###decorations", "Inspector###inspector", "Timeline###palette" })
                {
                    ImGui.Begin(title);
                    ImGui.TextUnformatted("Panel");
                    ImGui.End();
                }
            }
        }
        finally { ImGui.DestroyContext(context); }
    }

    private static ImVec2 Point(float x, float y) => new() { x = x, y = y };
}
