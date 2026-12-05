namespace SharpFAI.Editor.Android;

internal sealed unsafe class ApplicationRenderer : IDisposable
{
    private readonly IRenderer _renderer;
    private readonly IApplication _app;
    private bool _disposed;

    public ApplicationRenderer(IRenderer renderer, IApplication app)
    {
        _renderer = renderer;
        _app = app;
        try
        {
            _app.GraphicsCreated(_renderer.Graphics);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Render(double deltaSeconds, int width, int height)
    {
        _renderer.NewFrame();
        RenderOptions options = _app.BeginRender();
        _app.Render(deltaSeconds);
        _renderer.Render(_app.EndRender(), width, height, options);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            try { _renderer.WaitIdle(); }
            finally { _app.GraphicsDisposing(_renderer.Graphics); }
        }
        finally
        {
            _renderer.Dispose();
        }
    }
}
