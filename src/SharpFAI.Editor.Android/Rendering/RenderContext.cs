namespace SharpFAI.Editor.Android;

internal enum GraphicsBackend
{
    OpenGlEs
}

internal readonly record struct GraphicsContext(
    GraphicsBackend Backend,
    Func<string, nint>? GetOpenGlProcAddress = null);
