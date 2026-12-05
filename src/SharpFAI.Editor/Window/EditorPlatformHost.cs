using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

#if !ANDROID
using OpenTK.Windowing.GraphicsLibraryFramework;
#endif

namespace SharpFAI.Editor;

internal abstract unsafe class EditorPlatformHost
#if !ANDROID
    : GameWindow
#endif
{
    protected EditorPlatformHost(NativeWindowSettings settings)
#if !ANDROID
        : base(GameWindowSettings.Default, settings)
#endif
    {
    }

#if ANDROID
    public Vector2i ClientSize { get; set; }
    public Vector2i FramebufferSize { get; set; }
    public nint WindowPtr => 0;
    public string Title { get; set; } = "SharpFAI Editor";
    public bool IsFocused => true;
    public float UiScale { get; set; } = 1;

    protected virtual void OnLoad() { }
    protected virtual void OnRenderFrame(FrameEventArgs args) { }
    protected virtual void OnClosing(System.ComponentModel.CancelEventArgs e) { }
    protected virtual void OnFocusedChanged(FocusedChangedEventArgs e) { }
    protected virtual void OnUnload() { }
    public void Close() { }
#else
    public float UiScale => 1;
#endif
}
