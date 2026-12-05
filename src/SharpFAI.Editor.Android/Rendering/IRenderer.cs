using ImGui4NET;

namespace SharpFAI.Editor.Android;

internal unsafe interface IRenderer : IDisposable
{
    GraphicsContext Graphics { get; }
    void NewFrame();
    void Render(ImDrawData* data, int width, int height, RenderOptions options);
    void WaitIdle();
}

internal readonly record struct RenderOptions(bool ClearColor);
