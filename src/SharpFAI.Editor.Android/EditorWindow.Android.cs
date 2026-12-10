using ImGui4NET;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Widgets;
using static SharpFAI.Editor.Widgets.EditorControls;

namespace SharpFAI.Editor;

internal sealed partial class EditorWindow
{
    private Func<string?, Action<string>, bool>? _androidOpenDialog;
    private Func<string?, Action<string?>, bool, bool>? _androidSaveDialog;
    private Action? _androidClose;
    private bool _androidSoftKeyboard;
    private readonly HashSet<int> _androidGameplayTouches = [];
    private Vector2 _androidPlaybackCanvasMin;
    private Vector2 _androidPlaybackCanvasMax;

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

    internal void RenderAndroid(double deltaSeconds)
    {
        _androidPlaybackCanvasMin = _androidPlaybackCanvasMax = default;
        OnRenderFrame(new FrameEventArgs(deltaSeconds));
    }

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

    internal bool AndroidWantsSoftKeyboard =>
        _playbackView == PlaybackView.Manual && _androidSoftKeyboard;

    internal bool AndroidKeyDown(ImGuiKey key) => AndroidGameplayKey(key, pressed: true);

    internal void AndroidKeyUp(ImGuiKey key) => AndroidGameplayKey(key, pressed: false);

    internal void AndroidTextInput(uint codepoint)
    {
        if (codepoint == 0 || !AndroidWantsSoftKeyboard || !CanAcceptAndroidManualInput ||
            _playback is not { } renderer || ResumeAndroidManualPlay(renderer))
            return;
        double now = _playbackClock.Elapsed.TotalSeconds;
        if (renderer.HandleTextInputEvent(codepoint))
            return;
        int key = 0x10000 + (int)codepoint;
        renderer.PlayInput.PushExternalKey(key, true, now);
        renderer.PlayInput.PushExternalKey(key, false, now);
    }

    internal bool TryAndroidManualTouchDown(int pointerId, float x, float y)
    {
        if (!CanAcceptAndroidChartInput || !AndroidPointOverPlayback(x, y) || !PlaybackCanvasReceivesPoint(x, y) ||
            _playback is not { } renderer ||
            _playbackView != PlaybackView.Manual && !(renderer.IsPlaying && renderer.HasInputEvents) &&
            _branchPlayback is not { IsPlaying: true, HasInputEvents: true })
            return false;
        if (_androidGameplayTouches.Add(pointerId) && (_playbackView != PlaybackView.Manual || !ResumeAndroidManualPlay(renderer)))
        {
            bool consumed = renderer.HandleTouchInputEvent(pointerId, true);
            consumed |= _branchPlayback?.HandleTouchInputEvent(pointerId, true) == true;
            if (!consumed && _playbackView == PlaybackView.Manual)
                renderer.PlayInput.PushExternalTouch(pointerId, true, _playbackClock.Elapsed.TotalSeconds);
        }
        return true;
    }

    internal void AndroidManualTouchUp(int pointerId)
    {
        if (_androidGameplayTouches.Remove(pointerId))
        {
            _playback?.HandleTouchInputEvent(pointerId, false);
            _branchPlayback?.HandleTouchInputEvent(pointerId, false);
            _playback?.PlayInput.PushExternalTouch(pointerId, false, _playbackClock.Elapsed.TotalSeconds);
        }
    }

    internal void CancelAndroidManualTouches()
    {
        double now = _playbackClock.Elapsed.TotalSeconds;
        foreach (int pointerId in _androidGameplayTouches)
        {
            _playback?.PlayInput.PushExternalTouch(pointerId, false, now);
            _playback?.CancelTouchInputEvent(pointerId);
            _branchPlayback?.CancelTouchInputEvent(pointerId);
        }
        _androidGameplayTouches.Clear();
    }

    internal void CancelAndroidGameplayInput() => ReleasePlaybackInput();

    private unsafe bool CanAcceptAndroidChartInput =>
        HasCurrentPlayback &&
        ImGui.GetCurrentContext() != null && !ShortcutOverlayOpen && ImGui.GetIO()->WantTextInput == 0;

    private bool CanAcceptAndroidManualInput => CanAcceptAndroidChartInput &&
        _playbackView == PlaybackView.Manual && _playback?.PlayInput.Enabled == true;

    private static bool ResumeAndroidManualPlay(SharpFAI.Player.Engine.LevelRenderer renderer)
    {
        if (renderer.IsPlaying && !renderer.PlaySession.Failed && !renderer.PlaySession.Completed)
            return false;
        renderer.Play();
        return true;
    }

    private bool AndroidGameplayKey(ImGuiKey key, bool pressed)
    {
        if (_playback is not { } renderer || key is ImGuiKey.ImGuiKey_None or ImGuiKey.ImGuiKey_Escape)
            return false;
        if (pressed && !CanAcceptAndroidChartInput)
            return false;
        if (pressed && _multiTrackWindowFocused && _multiTrackPreview is { } preview)
            return preview.HandleInputEvent(key, true);
        if (!pressed) _multiTrackPreview?.HandleInputEvent(key, false);
        bool consumed = renderer.HandleInputEvent(key, pressed);
        consumed |= _branchPlayback?.HandleInputEvent(key, pressed) == true;
        if (consumed || _playbackView != PlaybackView.Manual ||
            key == ImGuiKey.ImGuiKey_Space && _applicationSettings.AllowSpacePause)
            return consumed;
        if (pressed && ResumeAndroidManualPlay(renderer))
            return false;
        renderer.PlayInput.PushExternalKey((int)key, pressed, _playbackClock.Elapsed.TotalSeconds);
        return false;
    }

    private bool AndroidPointOverPlayback(float x, float y) =>
        _androidPlaybackCanvasMax.X > _androidPlaybackCanvasMin.X &&
        _androidPlaybackCanvasMax.Y > _androidPlaybackCanvasMin.Y &&
        x >= _androidPlaybackCanvasMin.X && x <= _androidPlaybackCanvasMax.X &&
        y >= _androidPlaybackCanvasMin.Y && y <= _androidPlaybackCanvasMax.Y;

    private void DrawAndroidManualKeyboardToggle()
    {
        string label = L.IsChinese ? "键盘" : "Keyboard";
        ContinueToolbar(ButtonWidth(label));
        if (_androidSoftKeyboard) PushSelected();
        bool pressed = ImGui.Button(label + "###android-manual-keyboard", default) != 0;
        if (_androidSoftKeyboard) ImGui.PopStyleColor();
        if (pressed)
            _androidSoftKeyboard = !_androidSoftKeyboard;
        WidgetDraw.ItemTooltip(L.IsChinese ? "显示或隐藏手打软键盘" : "Show or hide the manual-play keyboard");
    }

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
        Func<string?, Action<string?>, bool, bool> save, Action close)
    {
        _androidOpenDialog = open;
        _androidSaveDialog = save;
        _androidClose = close;
    }
}
