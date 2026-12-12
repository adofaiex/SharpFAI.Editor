using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SharpFAI.Player.Desktop;

internal sealed class ApplicationWindowModeController
{
    private sealed record WindowedPlacement(Vector2i Location, Vector2i Size, WindowBorder Border, WindowState State);

    private WindowedPlacement? _windowed;
    private Vector2i _defaultWindowedSize;
    private ApplicationWindowResolution? _resolution;
    private Vector2i? _pendingWindowedSize;
    private bool _togglePending;

    public bool IsFullscreen => _windowed is not null;

    public static bool IsToggleShortcut(KeyboardKeyEventArgs args) =>
        args.Alt && args.Key is Keys.Enter or Keys.KeyPadEnter;

    public void RequestToggle() => _togglePending = !_togglePending;

    public void ApplySettings(GameWindow window, ApplicationSettings settings)
    {
        if (_resolution is null)
            _defaultWindowedSize = window.ClientSize;
        var resolution = settings.WindowResolution;
        if (_resolution != resolution)
        {
            if (resolution != default)
                _pendingWindowedSize = new Vector2i(resolution.Width, resolution.Height);
            else if (_resolution is not null)
                _pendingWindowedSize = _defaultWindowedSize;
            _resolution = resolution;
        }
        Apply(window, settings.WindowMode);
    }

    public ApplicationWindowMode? ApplyPending(GameWindow window)
    {
        if (!_togglePending)
            return null;
        _togglePending = false;
        var mode = IsFullscreen ? ApplicationWindowMode.Windowed : ApplicationWindowMode.Fullscreen;
        Apply(window, mode);
        return IsFullscreen ? ApplicationWindowMode.Fullscreen : ApplicationWindowMode.Windowed;
    }

    private void Apply(GameWindow window, ApplicationWindowMode mode)
    {
        if (mode == ApplicationWindowMode.Windowed)
        {
            if (_windowed is { } placement)
            {
                _windowed = null;
                window.WindowState = WindowState.Normal;
                window.WindowBorder = placement.Border;
                window.ClientLocation = placement.Location;
                window.ClientSize = placement.Size;
                if (_pendingWindowedSize is null)
                    window.WindowState = placement.State;
            }
            if (_pendingWindowedSize is { } size)
            {
                _pendingWindowedSize = null;
                ResizeWindowed(window, size);
            }
            return;
        }

        if (mode != ApplicationWindowMode.Fullscreen || IsFullscreen ||
            (Monitors.GetMonitorFromWindow(window) ?? Monitors.GetPrimaryMonitor()) is not { } monitor)
            return;

        WindowState state = window.WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        window.WindowState = WindowState.Normal;
        _windowed = new(window.ClientLocation, window.ClientSize, window.WindowBorder, state);

        // A desktop window covering the monitor keeps normal focus and stacking behavior.
        window.WindowBorder = WindowBorder.Hidden;
        window.ClientLocation = monitor.ClientArea.Min;
        window.ClientSize = monitor.ClientArea.Size;
    }

    private static unsafe void ResizeWindowed(GameWindow window, Vector2i requested)
    {
        window.WindowState = WindowState.Normal;
        var workArea = (Monitors.GetMonitorFromWindow(window) ?? Monitors.GetPrimaryMonitor())?.WorkArea;
        if (workArea is not { } area)
        {
            window.ClientSize = requested;
            return;
        }

        GLFW.GetWindowFrameSize(window.WindowPtr, out int left, out int top, out int right, out int bottom);
        window.ClientSize = new Vector2i(
            Math.Min(requested.X, Math.Max(1, area.Size.X - left - right)),
            Math.Min(requested.Y, Math.Max(1, area.Size.Y - top - bottom)));
        // The native minimum size can take precedence on small displays.
        Vector2i size = window.ClientSize;
        Vector2i min = area.Min + new Vector2i(left, top);
        Vector2i max = area.Max - size - new Vector2i(right, bottom);
        Vector2i location = window.ClientLocation;
        window.ClientLocation = new Vector2i(
            Math.Clamp(location.X, min.X, Math.Max(min.X, max.X)),
            Math.Clamp(location.Y, min.Y, Math.Max(min.Y, max.Y)));
    }
}
