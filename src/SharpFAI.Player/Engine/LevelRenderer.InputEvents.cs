using ImGui4NET;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpFAI.Player.Engine.Play;

namespace SharpFAI.Player.Engine;

public sealed unsafe partial class LevelRenderer
{
    private HashSet<int>? _inputEventHeld;
    internal bool HasInputEvents => _imageDecorations?.HasInputEvents == true;
    internal HoldSoundTimeline.State CurrentHoldSound => _imageDecorations?.HoldSounds?.At(_playTime) ?? HoldSoundTimeline.Default;
    internal DefaultTextTimeline.State? CurrentDefaultText => _imageDecorations?.DefaultTexts?.At(_playTime);

    /// <summary>Deliver a physical key to SetInputEvent, including during automatic playback.
    /// Returns true when the active rule consumes the press instead of judging it as a hit.</summary>
    public bool HandleInputEvent(Keys key, bool pressed) => key is not (Keys.Unknown or Keys.Escape) &&
        HandleChartInput((int)key, InputEventKeys.Targets(key), pressed);

    public bool HandleInputEvent(MouseButton button, bool pressed) => button is MouseButton.Left or MouseButton.Right &&
        HandleChartInput(1024 + (int)button, 1, pressed);

    public bool HandleInputEvent(ImGuiKey key, bool pressed) => key is not (ImGuiKey.ImGuiKey_None or ImGuiKey.ImGuiKey_Escape) &&
        HandleChartInput(4096 + (int)key, InputEventKeys.Targets(key), pressed);

    internal bool HandleTouchInputEvent(int pointerId, bool pressed) =>
        HandleChartInput(2048 + pointerId, 1, pressed);

    internal void CancelTouchInputEvent(int pointerId) => _inputEventHeld?.Remove(2048 + pointerId);

    internal bool HandleTextInputEvent(uint codepoint)
    {
        Keys key = codepoint is >= 'a' and <= 'z' ? Keys.A + (int)(codepoint - 'a') :
            codepoint is >= 'A' and <= 'Z' ? Keys.A + (int)(codepoint - 'A') :
            codepoint == ' ' ? Keys.Space : Keys.Unknown;
        int code = 0x10000 + (int)codepoint;
        bool consumed = HandleChartInput(code, InputEventKeys.Targets(key), true);
        HandleChartInput(code, InputEventKeys.Targets(key), false);
        return consumed;
    }

    private bool HandleChartInput(int code, int targets, bool pressed)
    {
        if (!IsPlaying || IsLoading || _imageDecorations is not { } timeline ||
            !timeline.HasInputEvents)
        {
            if (!pressed) _inputEventHeld?.Remove(code);
            return false;
        }
        var held = _inputEventHeld ??= [];
        if (!(pressed ? held.Add(code) : held.Remove(code)))
            return false;
        return timeline.TriggerInput(targets, pressed, _playTime);
    }

    /// <summary>Release captured input on focus loss without firing gameplay effects.</summary>
    public void ReleaseInputEvents() => _inputEventHeld?.Clear();
}
