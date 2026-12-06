using ImGui4NET;

namespace SharpFAI.Editor.Android;

internal interface IApplication : IDisposable
{
    void Create();
    void Resize(int width, int height);
    void GraphicsCreated(in GraphicsContext context);
    void GraphicsDisposing(in GraphicsContext context);
    RenderOptions BeginRender();
    void Render(double deltaSeconds);
    unsafe ImDrawData* EndRender();
    void KeyDown(ImGuiKey key);
    void KeyUp(ImGuiKey key);
    void TextInput(uint codepoint);
    bool TryManualTouchDown(int pointerId, float x, float y);
    void ManualTouchUp(int pointerId);
    void CancelManualTouches();
    void Scroll(float x, float y);
    bool BackPressed();
    bool WantsSoftKeyboard { get; }
}
