using System.Runtime.InteropServices;
using Android.Runtime;
using Android.Views;

namespace SharpFAI.Editor.Android.Host;

internal sealed unsafe class AndroidWindow : IDisposable
{
    public AndroidWindow(Surface surface)
    {
        Handle = ANativeWindow_fromSurface(JNIEnv.Handle, surface.Handle);
        GC.KeepAlive(surface);
        if (Handle == 0)
            throw new InvalidOperationException("Could not acquire the Android native window.");
    }

    public nint Handle { get; private set; }

    public void SetBufferFormat(int format)
    {
        int result = ANativeWindow_setBuffersGeometry(Handle, 0, 0, format);
        if (result != 0)
            throw new InvalidOperationException($"Could not set the Android window buffer format: {result}.");
    }

    public void Dispose()
    {
        if (Handle != 0)
        {
            ANativeWindow_release(Handle);
            Handle = 0;
        }
    }

    [DllImport("libandroid.so")]
    private static extern nint ANativeWindow_fromSurface(nint env, nint surface);

    [DllImport("libandroid.so")]
    private static extern int ANativeWindow_setBuffersGeometry(nint window, int width, int height, int format);

    [DllImport("libandroid.so")]
    private static extern void ANativeWindow_release(nint window);
}
