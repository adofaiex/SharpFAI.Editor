using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpHook;
using SharpHook.Data;
using SharpHook.Providers;

namespace SharpFAI.Player.Desktop;

/// <summary>Timestamp manual keys on the hook thread. Only the window thread touches gameplay and ImGui.</summary>
internal sealed class ManualPlayKeyboard(Stopwatch clock, Action<KeyboardKeyEventArgs, bool, double> dispatch,
    Func<IGlobalHook>? createHook = null, Func<bool>? isForeground = null) : IDisposable
{
    private readonly record struct KeyChange(KeyboardKeyEventArgs Args, bool Pressed, double Time);
    private readonly HashSet<Keys> _held = [];
    // One second of 8,000 down/up pairs per buffer. Longer stalls grow the lists, never overwrite a release.
    private const int InitialCapacity = 8_000 * 2;
    private readonly Lock _gate = new();
    private List<KeyChange> _incoming = [];
    private List<KeyChange> _reading = [];
    private volatile bool _ready;
    private Task _lifetime = Task.CompletedTask;
    private TaskCompletionSource? _stop;

    internal bool IsActive { get; private set; }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    // Resolve GLFW's native handle on the window thread. Only the Win32 check runs on the hook thread.
    internal static unsafe Func<bool>? ForegroundCheck(Window* window)
    {
        if (!OperatingSystem.IsWindows() || window == null) return null;
        nint handle = GLFW.GetWin32Window(window);
        return handle == 0 ? null : () => GetForegroundWindow() == handle;
    }

    private void SetActive(bool active)
    {
        if (active == IsActive) return;
        lock (_gate)
        {
            if (active)
            {
                _incoming.EnsureCapacity(InitialCapacity);
                _reading.EnsureCapacity(InitialCapacity);
            }
            _incoming.Clear();
            IsActive = active;
        }
    }

    // Switch sources between frames, keeping GLFW available during startup and on unsupported desktops.
    public void Update(bool enabled)
    {
        if (!enabled)
        {
            SetActive(false);
            _stop?.TrySetResult();
            _stop = null;
            return;
        }

        if (_stop == null && _lifetime.IsCompleted)
        {
            _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _lifetime = RunHook(_stop.Task);
        }
        SetActive(_ready && _stop != null);
    }

    public void Reset()
    {
        Update(false);
        _held.Clear();
    }

    public void Dispose() => Reset();

    public void WindowKey(KeyboardKeyEventArgs args, bool pressed)
    {
        if (args.IsRepeat || IsActive && args.Key is not (Keys.Unknown or Keys.F25))
            return;

        // A key may already be down when the hook starts (e.g. M to enter manual play).
        if (pressed) _held.Add(args.Key);
        else _held.Remove(args.Key);
        dispatch(args, pressed, clock.Elapsed.TotalSeconds);
    }

    // Timestamp the swap on the same clock as Capture. Keys arriving during dispatch belong to
    // the next frame and must not be clamped to its start by a later call to the playback clock.
    public double? Drain()
    {
        if (!IsActive) return null;
        double frameEnd;
        lock (_gate)
        {
            frameEnd = clock.Elapsed.TotalSeconds;
            (_reading, _incoming) = (_incoming, _reading);
        }
        foreach (var change in _reading)
        {
            if (!IsActive) break;
            if (change.Pressed ? !_held.Add(change.Args.Key) : !_held.Remove(change.Args.Key))
                continue;
            dispatch(change.Args, change.Pressed, change.Time);
        }
        _reading.Clear();
        return frameEnd;
    }

    private static IGlobalHook CreateHook()
    {
        UioHookProvider.Instance.KeyTypedEnabled = false;
        return new SimpleGlobalHook(GlobalHookType.Keyboard, runAsyncOnBackgroundThread: true);
    }

    private async Task RunHook(Task stop)
    {
        try
        {
            using var hook = createHook?.Invoke() ?? CreateHook();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            hook.HookEnabled += (_, _) => started.TrySetResult();
            hook.KeyPressed += (_, e) => Capture(e, true);
            hook.KeyReleased += (_, e) => Capture(e, false);
            Task running = hook.RunAsync();
            // Stop before HookEnabled can be a no-op. Wait for startup even on a quick focus change.
            if (await Task.WhenAny(started.Task, running).ConfigureAwait(false) == started.Task)
            {
                _ready = !stop.IsCompleted;
                await Task.WhenAny(stop, running).ConfigureAwait(false);
                _ready = false;
                if (!running.IsCompleted) hook.Stop();
            }
            await running.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HookException or DllNotFoundException or EntryPointNotFoundException
                                   or BadImageFormatException or TypeInitializationException or PlatformNotSupportedException)
        {
            Trace.TraceWarning($"SharpHook unavailable, using window keyboard input: {ex.Message}");
        }
        finally
        {
            _ready = false;
        }
    }

    private void Capture(KeyboardHookEventArgs e, bool pressed)
    {
        Keys key = MapKey(e.Data.KeyCode);
        if (key == Keys.Unknown || isForeground?.Invoke() == false) return;
        EventMask mask = e.RawEvent.Mask;
        KeyModifiers modifiers = 0;
        if ((mask & EventMask.Shift) != 0) modifiers |= KeyModifiers.Shift;
        if ((mask & EventMask.Ctrl) != 0) modifiers |= KeyModifiers.Control;
        if ((mask & EventMask.Alt) != 0) modifiers |= KeyModifiers.Alt;
        if ((mask & EventMask.Meta) != 0) modifiers |= KeyModifiers.Super;
        var args = new KeyboardKeyEventArgs(key, e.Data.RawCode, modifiers, false);
        lock (_gate)
        {
            if (!IsActive) return;
            _incoming.Add(new(args, pressed, clock.Elapsed.TotalSeconds));
            // SharpFAI.Macro generates a Windows keyboard message pair per note, plus WM_CHAR.
            // Once queued, plain simulated gameplay letters need no second trip through GLFW.
            if (isForeground != null && e.IsEventSimulated && modifiers == 0 && key is >= Keys.A and <= Keys.Z)
                e.SuppressEvent = true;
        }
    }

    internal static Keys MapKey(KeyCode code) => code switch
    {
        >= KeyCode.VcA and <= KeyCode.VcZ => Keys.A + (code - KeyCode.VcA),
        >= KeyCode.Vc0 and <= KeyCode.Vc9 => Keys.D0 + (code - KeyCode.Vc0),
        >= KeyCode.VcF1 and <= KeyCode.VcF12 => Keys.F1 + (code - KeyCode.VcF1),
        >= KeyCode.VcF13 and <= KeyCode.VcF24 => Keys.F13 + (code - KeyCode.VcF13),
        >= KeyCode.VcNumPad0 and <= KeyCode.VcNumPad9 => Keys.KeyPad0 + (code - KeyCode.VcNumPad0),
        KeyCode.VcNumPadEnter => Keys.KeyPadEnter, KeyCode.VcNumPadDecimal => Keys.KeyPadDecimal,
        KeyCode.VcNumPadDivide => Keys.KeyPadDivide, KeyCode.VcNumPadMultiply => Keys.KeyPadMultiply,
        KeyCode.VcNumPadAdd => Keys.KeyPadAdd, KeyCode.VcNumPadSubtract => Keys.KeyPadSubtract,
        KeyCode.VcNumPadEquals => Keys.KeyPadEqual, KeyCode.VcNumLock => Keys.NumLock,
        KeyCode.VcEscape => Keys.Escape, KeyCode.VcEnter => Keys.Enter, KeyCode.VcSpace => Keys.Space,
        KeyCode.VcTab => Keys.Tab, KeyCode.VcBackspace => Keys.Backspace, KeyCode.VcCapsLock => Keys.CapsLock,
        KeyCode.VcLeftShift => Keys.LeftShift, KeyCode.VcRightShift => Keys.RightShift,
        KeyCode.VcLeftControl => Keys.LeftControl, KeyCode.VcRightControl => Keys.RightControl,
        KeyCode.VcLeftAlt => Keys.LeftAlt, KeyCode.VcRightAlt => Keys.RightAlt,
        KeyCode.VcLeftMeta => Keys.LeftSuper, KeyCode.VcRightMeta => Keys.RightSuper,
        KeyCode.VcContextMenu => Keys.Menu, KeyCode.VcPrintScreen => Keys.PrintScreen,
        KeyCode.VcScrollLock => Keys.ScrollLock, KeyCode.VcPause => Keys.Pause,
        KeyCode.VcInsert => Keys.Insert, KeyCode.VcDelete => Keys.Delete,
        KeyCode.VcHome => Keys.Home, KeyCode.VcEnd => Keys.End,
        KeyCode.VcPageUp => Keys.PageUp, KeyCode.VcPageDown => Keys.PageDown,
        KeyCode.VcLeft => Keys.Left, KeyCode.VcRight => Keys.Right,
        KeyCode.VcUp => Keys.Up, KeyCode.VcDown => Keys.Down,
        KeyCode.VcBackQuote => Keys.GraveAccent, KeyCode.VcQuote => Keys.Apostrophe,
        KeyCode.VcMinus => Keys.Minus, KeyCode.VcEquals => Keys.Equal,
        KeyCode.VcOpenBracket => Keys.LeftBracket, KeyCode.VcCloseBracket => Keys.RightBracket,
        KeyCode.VcBackslash => Keys.Backslash, KeyCode.VcSemicolon => Keys.Semicolon,
        KeyCode.VcComma => Keys.Comma, KeyCode.VcPeriod => Keys.Period, KeyCode.VcSlash => Keys.Slash,
        _ => Keys.Unknown
    };
}
