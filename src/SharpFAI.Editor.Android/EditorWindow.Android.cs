using ImGui4NET;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;

namespace SharpFAI.Editor;

internal sealed partial class EditorWindow
{
    private Func<string?, Action<string>, bool>? _androidOpenDialog;
    private Func<string?, Action<string>, bool>? _androidSaveDialog;

    internal EditorWindow(EditorCatalog catalog, EditorDocument document, string? commandLineLanguage)
        : base(null!)
    {
        _catalog = catalog;
        _document = document;
        _commandLineLanguage = commandLineLanguage;
    }

    internal void InitializeAndroid(int width, int height, float uiScale)
    {
        UiScale = uiScale;
        ResizeAndroid(width, height);
        OnLoad();
    }

    internal void ResizeAndroid(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        ClientSize = new Vector2i(width, height);
        FramebufferSize = new Vector2i(width, height);
    }

    internal void RenderAndroid(double deltaSeconds) =>
        OnRenderFrame(new FrameEventArgs(deltaSeconds));

    internal unsafe void FocusAndroid(bool focused)
    {
        if (ImGui.GetCurrentContext() != null)
            ImGuiIO.AddFocusEvent(ImGui.GetIO(), (byte)(focused ? 1 : 0));
        if (focused)
            return;
        _spacePressModifiers = null;
        ResetCanvasGesture();
        _dragDecoration = null;
        ReleasePlaybackInput();
    }

    internal void CloseAndroid() => OnUnload();

    internal bool HandleAndroidBack()
    {
        if (_playbackView == PlaybackView.Edit)
            return false;
        ReturnToEdit();
        return true;
    }

    internal void CloseAndroidAfterConfirmation(Action close) =>
        Confirm(() =>
        {
            _allowClose = true;
            close();
        });

    internal void ConfigureAndroidFileDialogs(
        Func<string?, Action<string>, bool> open,
        Func<string?, Action<string>, bool> save)
    {
        _androidOpenDialog = open;
        _androidSaveDialog = save;
    }
}
