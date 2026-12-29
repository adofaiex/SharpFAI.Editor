using System.Runtime.InteropServices;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpFAI.ModApi;

namespace SharpFAI.Player.Engine.Play;

public sealed class PlayInput
{
    public readonly record struct KeyEvent(double Time, bool Pressed, int Code);

    private readonly HashSet<int> _held = [];
    private readonly List<KeyEvent> _pending = [];
    private readonly List<KeyEvent> _physical = [];

    public bool Enabled { get; set; }
    public double MarginMultiplier { get; set; } = 1.0;
    public int PendingCount => _pending.Count;
    internal ReadOnlySpan<KeyEvent> Pending => CollectionsMarshal.AsSpan(_pending);

    public bool IsHitKey(Keys key) => key is not (Keys.Escape or Keys.Unknown);

    public bool Push(Keys key, bool pressed, double time) =>
        IsHitKey(key) && PushCore((int)key, pressed, time);

    public bool Push(MouseButton button, bool pressed, double time) =>
        (button is MouseButton.Left or MouseButton.Right) && PushCore(1024 + (int)button, pressed, time);

    /// <summary>Queue a platform-specific gameplay input such as an Android hardware key.</summary>
    public bool PushExternalKey(int keyCode, bool pressed, double time) =>
        keyCode > 0 && PushCore(4096 + keyCode, pressed, time);

    internal bool PushExternalTouch(int pointerId, bool pressed, double time) =>
        (uint)pointerId < 2048 && PushCore(2048 + pointerId, pressed, time);

    private bool PushCore(int code, bool pressed, double time)
    {
        if (!Enabled || !(pressed ? _held.Add(code) : _held.Remove(code)))
            return false;

        _pending.Add(new KeyEvent(time, pressed, code));
        return pressed;
    }

    public void Clear() => _pending.Clear();

    // Virtual keys have a separate namespace. Merge in linear time, keeping down/up order at equal times.
    internal void MergeModKeys(ReadOnlySpan<ManualKeyEvent> events, double start, double end,
        double frameStart, double frameEnd)
    {
        if (events.IsEmpty) return;
        _physical.AddRange(_pending);
        _pending.Clear();
        int next = 0;
        foreach (var e in events)
        {
            double fraction = end > start ? Math.Clamp((e.Time - start) / (end - start), 0, 1) : 1;
            double time = frameStart + (frameEnd - frameStart) * fraction;
            while (next < _physical.Count && _physical[next].Time <= time)
                _pending.Add(_physical[next++]);
            PushCore(-e.Key, e.Pressed, time);
        }
        while (next < _physical.Count) _pending.Add(_physical[next++]);
        _physical.Clear();
    }

    internal void ReleaseModKeys(double time)
    {
        foreach (int code in _held)
            if (code < 0) _pending.Insert(0, new(time, false, code));
        _held.RemoveWhere(static code => code < 0);
    }

    // Window focus changes do not release an in-process provider's sustained notes.
    internal void ReleasePhysicalKeys(double time)
    {
        foreach (int code in _held)
            if (code >= 0 && Enabled) _pending.Add(new(time, false, code));
        _held.RemoveWhere(static code => code >= 0);
    }

    internal void DiscardFrozenEvents(int? holdKey, double frameTime)
    {
        _pending.Clear();
        // Paused taps do not score. A hold that was released must end at the frozen
        // chart time, before the next playing frame advances the clock.
        if (holdKey is int code && !_held.Contains(code))
            _pending.Add(new KeyEvent(frameTime, false, code));
    }

    public void ReleaseAll(double? time = null)
    {
        if (Enabled && time is double timestamp)
        {
            foreach (int code in _held)
                _pending.Add(new KeyEvent(timestamp, false, code));
        }
        _held.Clear();
    }
}
