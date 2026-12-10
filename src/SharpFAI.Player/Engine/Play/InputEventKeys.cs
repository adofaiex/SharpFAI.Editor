using ImGui4NET;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SharpFAI.Player.Engine.Play;

// Bits follow the original InputEventTarget values. Any is always included.
internal static class InputEventKeys
{
    internal static int Targets(Keys key) => 1 | (key switch
    {
        Keys.Q or Keys.W or Keys.E or Keys.R or Keys.T or Keys.CapsLock or
        Keys.A or Keys.S or Keys.D or Keys.F or Keys.G or Keys.LeftShift or
        Keys.Z or Keys.X or Keys.C or Keys.V or Keys.B => 1 << 1,
        Keys.Y or Keys.U or Keys.I or Keys.O or Keys.P or Keys.LeftBracket or Keys.RightBracket or
        Keys.H or Keys.J or Keys.K or Keys.L or Keys.Semicolon or Keys.Apostrophe or
        Keys.N or Keys.M or Keys.Comma or Keys.Period or Keys.Slash or Keys.RightShift => 1 << 2,
        Keys.Enter => (1 << 2) | (1 << 3),
        Keys.Space or Keys.KeyPadEnter => 1 << 3,
        Keys.Up => 1 << 4,
        Keys.Down => 1 << 5,
        Keys.Left => 1 << 6,
        Keys.Right => 1 << 7,
        _ => 0,
    });

    internal static int Targets(ImGuiKey key) => key switch
    {
        >= ImGuiKey.ImGuiKey_A and <= ImGuiKey.ImGuiKey_Z => Targets(Keys.A + (key - ImGuiKey.ImGuiKey_A)),
        ImGuiKey.ImGuiKey_Space => Targets(Keys.Space),
        ImGuiKey.ImGuiKey_Enter => Targets(Keys.Enter),
        ImGuiKey.ImGuiKey_KeypadEnter => Targets(Keys.KeyPadEnter),
        ImGuiKey.ImGuiKey_LeftArrow => Targets(Keys.Left),
        ImGuiKey.ImGuiKey_RightArrow => Targets(Keys.Right),
        ImGuiKey.ImGuiKey_UpArrow => Targets(Keys.Up),
        ImGuiKey.ImGuiKey_DownArrow => Targets(Keys.Down),
        ImGuiKey.ImGuiKey_LeftShift => Targets(Keys.LeftShift),
        ImGuiKey.ImGuiKey_RightShift => Targets(Keys.RightShift),
        ImGuiKey.ImGuiKey_CapsLock => Targets(Keys.CapsLock),
        ImGuiKey.ImGuiKey_LeftBracket => Targets(Keys.LeftBracket),
        ImGuiKey.ImGuiKey_RightBracket => Targets(Keys.RightBracket),
        ImGuiKey.ImGuiKey_Semicolon => Targets(Keys.Semicolon),
        ImGuiKey.ImGuiKey_Apostrophe => Targets(Keys.Apostrophe),
        ImGuiKey.ImGuiKey_Comma => Targets(Keys.Comma),
        ImGuiKey.ImGuiKey_Period => Targets(Keys.Period),
        ImGuiKey.ImGuiKey_Slash => Targets(Keys.Slash),
        _ => 1,
    };
}
