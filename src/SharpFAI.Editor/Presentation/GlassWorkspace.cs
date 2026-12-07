using System.Text.Json;
using ImGui4NET;
using SharpFAI.Player;

namespace SharpFAI.Editor.Presentation;

internal sealed record GlassWorkspacePreferences
{
    public const int CurrentLayoutRevision = 1;

    public float Opacity { get; init; } = .62f;
    public float Blur { get; init; }
    public bool DimDuringPlayback { get; init; } = true;
    public bool Docked { get; init; } = true;
    public bool LockLayout { get; init; }
    public bool WindowedCanvas { get; init; }
    public bool CanvasMaximized { get; init; }
    public int LayoutRevision { get; init; }

    public GlassWorkspacePreferences Normalize() => this with
    {
        Opacity = float.IsFinite(Opacity) ? Math.Clamp(Opacity, .2f, .95f) : .62f,
        Blur = float.IsFinite(Blur) ? Math.Clamp(Blur, 0, 36) : 0,
        CanvasMaximized = WindowedCanvas && CanvasMaximized,
    };
}

internal sealed class GlassWorkspaceStore(string path)
{
    public GlassWorkspacePreferences Load()
    {
        try
        {
            return (JsonSerializer.Deserialize<GlassWorkspacePreferences>(File.ReadAllText(path)) ?? new()).Normalize();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(GlassWorkspacePreferences preferences)
    {
        string? temporary = null;
        try
        {
            string destination = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences.Normalize(), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, destination, overwrite: true);
            temporary = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[Glass] Could not save workspace: {error.Message}");
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

internal readonly record struct GlassWorkspaceBounds(float Width, float Height, float Scale, float MenuFontSize = 0,
    ApplicationThemeRuntime? Theme = null)
{
    private float Size(string id, float fallback) => (Theme?.Metric(id) ?? fallback) * Scale;
    public float Margin => Size("WorkspaceMargin", 14);
    public float Gap => Size("WorkspaceGap", 10);
    public float HeaderHeight => Math.Max(Size("MenuHeight", 38), MenuFontSize +
        Math.Max(16 * Scale, 2 * (Theme?.Size("FramePaddingY", 4 * Scale) ?? 4 * Scale) + 4 * Scale));
    public float ContentTop => Margin + HeaderHeight + Gap;
    public float ContentHeight => Math.Max(80, Height - ContentTop - Margin);
    public float ContentWidth => Math.Max(80, Width - 2 * Margin);
    public float LeftWidth => Math.Min(Size("LeftPanelWidth", 285), ContentWidth * (Theme?.Settings.Metrics.ContainsKey("LeftPanelWidth") == true ? .4f : .32f));
    public float RightWidth => Math.Min(Size("RightPanelWidth", 265), ContentWidth * (Theme?.Settings.Metrics.ContainsKey("RightPanelWidth") == true ? .4f : .30f));
    public float FooterHeight => Math.Min(Size("FooterHeight", 290), ContentHeight * (Theme?.Settings.Metrics.ContainsKey("FooterHeight") == true ? .65f : .5f));
    public float SideHeight => Math.Max(60, ContentHeight - FooterHeight - Gap);
}

internal readonly record struct GlassDockSlots(uint Left, uint Right, uint Footer, uint Center);

internal static unsafe class GlassDockLayout
{
    internal static uint Id => ImGui.ImHashStr("SharpFAI.Glass.Workspace", 0, 0);
    internal static uint FloatingLeftId => ImGui.ImHashStr("SharpFAI.Glass.FloatingSettings", 0, 0);
    internal const ImGuiDockNodeFlags Flags = ImGuiDockNodeFlags.ImGuiDockNodeFlags_PassthruCentralNode |
        ImGuiDockNodeFlags.ImGuiDockNodeFlags_NoDockingInCentralNode;

    internal static ImGuiDockNodeFlags CanvasFlags(bool windowedCanvas) => windowedCanvas
        ? Flags & ~ImGuiDockNodeFlags.ImGuiDockNodeFlags_NoDockingInCentralNode : Flags;

    internal static GlassDockSlots Build(GlassWorkspaceBounds bounds, ImVec2 origin, bool docked,
        string settings, string decorations, string inspector, string footer)
    {
        ImGui.DockBuilderRemoveNode(Id);
        ImGui.DockBuilderRemoveNode(FloatingLeftId);
        ImGui.DockBuilderAddNode(Id, (int)ImGuiDockNodeFlagsPrivate.ImGuiDockNodeFlags_DockSpace);
        ImGui.DockBuilderSetNodePos(Id, Point(origin.x + bounds.Margin, origin.y + bounds.ContentTop));
        ImGui.DockBuilderSetNodeSize(Id, Point(bounds.ContentWidth, bounds.ContentHeight));
        uint center = Id, left = 0, right = 0, bottom = 0;
        if (docked)
        {
            bottom = ImGui.DockBuilderSplitNode(center, ImGuiDir.ImGuiDir_Down,
                bounds.FooterHeight / bounds.ContentHeight, null, &center);
            left = ImGui.DockBuilderSplitNode(center, ImGuiDir.ImGuiDir_Left,
                bounds.LeftWidth / bounds.ContentWidth, null, &center);
            right = ImGui.DockBuilderSplitNode(center, ImGuiDir.ImGuiDir_Right,
                bounds.RightWidth / Math.Max(1, bounds.ContentWidth - bounds.LeftWidth), null, &center);
            ImGui.DockBuilderDockWindow(inspector, right);
            ImGui.DockBuilderDockWindow(footer, bottom);
        }
        else
        {
            // A floating native dock node keeps Settings and Decorations in one tabbed capsule.
            left = ImGui.DockBuilderAddNode(FloatingLeftId, 0);
            ImGui.DockBuilderSetNodePos(left, Point(origin.x + bounds.Margin, origin.y + bounds.ContentTop));
            ImGui.DockBuilderSetNodeSize(left, Point(bounds.LeftWidth, bounds.SideHeight));
        }
        ImGui.DockBuilderDockWindow(settings, left);
        ImGui.DockBuilderDockWindow(decorations, left);
        if (!docked) ImGui.DockBuilderFinish(left);
        ImGui.DockBuilderFinish(Id);
        return new(left, right, bottom, center);
    }

    private static ImVec2 Point(float x, float y) => new() { x = x, y = y };
}
