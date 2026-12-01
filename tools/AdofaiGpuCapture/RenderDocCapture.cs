using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AdofaiGpuCapture;

internal sealed class RenderDocCapture
{
    // Prefix of RENDERDOC_API_1_1_2, as defined in renderdoc_app.h.
    private const int ApiVersion = 10102;
    private const int SetTemplateSlot = 11;
    private const int CaptureCountSlot = 13;
    private const int GetCaptureSlot = 14;
    private const int TriggerCaptureSlot = 15;

    private readonly SetTemplate _setTemplate;
    private readonly GetCaptureCount _getCaptureCount;
    private readonly GetCapture _getCapture;
    private readonly TriggerCapture _triggerCapture;

    private RenderDocCapture(IntPtr api)
    {
        _setTemplate = Bind<SetTemplate>(api, SetTemplateSlot);
        _getCaptureCount = Bind<GetCaptureCount>(api, CaptureCountSlot);
        _getCapture = Bind<GetCapture>(api, GetCaptureSlot);
        _triggerCapture = Bind<TriggerCapture>(api, TriggerCaptureSlot);
    }

    public static RenderDocCapture? TryCreate(out string? error)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            error = "GPU capture with RenderDoc is currently supported on Windows.";
            return null;
        }

        // RenderDoc must hook graphics device creation. By the time Unity loads the mod,
        // the application has already created its device.
        IntPtr module = GetModuleHandle("renderdoc.dll");
        if (module == IntPtr.Zero)
        {
            error = "Launch ADOFAI through RenderDoc to enable full GPU capture.";
            return null;
        }

        IntPtr address = GetProcAddress(module, "RENDERDOC_GetAPI");
        if (address == IntPtr.Zero)
        {
            error = "The loaded RenderDoc DLL does not export RENDERDOC_GetAPI.";
            return null;
        }

        var getApi = Marshal.GetDelegateForFunctionPointer<GetApi>(address);
        if (getApi(ApiVersion, out IntPtr api) != 1 || api == IntPtr.Zero)
        {
            error = "The loaded RenderDoc DLL does not support app API 1.1.2.";
            return null;
        }

        try
        {
            var capture = new RenderDocCapture(api);
            error = null;
            return capture;
        }
        catch (MissingMethodException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    public uint CaptureCount => _getCaptureCount();

    public void TriggerFrame(string outputPathTemplate)
    {
        string path = Path.GetFullPath(outputPathTemplate);
        byte[] utf8 = Encoding.UTF8.GetBytes(path + '\0');
        GCHandle pinned = GCHandle.Alloc(utf8, GCHandleType.Pinned);
        try
        {
            _setTemplate(pinned.AddrOfPinnedObject());
        }
        finally
        {
            pinned.Free();
        }
        _triggerCapture();
    }

    public string? GetCapturePath(uint index)
    {
        uint length = 0;
        if (_getCapture(index, IntPtr.Zero, ref length, IntPtr.Zero) != 1 || length == 0)
            return null;

        int bytes = checked((int)length);
        IntPtr buffer = Marshal.AllocHGlobal(checked(bytes + 1));
        try
        {
            if (_getCapture(index, buffer, ref length, IntPtr.Zero) != 1)
                return null;

            byte[] utf8 = new byte[Math.Min(bytes, checked((int)length))];
            Marshal.Copy(buffer, utf8, 0, utf8.Length);
            int terminator = Array.IndexOf(utf8, (byte)0);
            return Encoding.UTF8.GetString(utf8, 0, terminator < 0 ? utf8.Length : terminator);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static T Bind<T>(IntPtr api, int slot) where T : Delegate
    {
        IntPtr address = Marshal.ReadIntPtr(api, slot * IntPtr.Size);
        if (address == IntPtr.Zero)
            throw new MissingMethodException($"The loaded RenderDoc app API is missing {typeof(T).Name}.");
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandle(string moduleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string exportName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetApi(int version, out IntPtr api);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetTemplate(IntPtr path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetCaptureCount();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetCapture(uint index, IntPtr path, ref uint pathLength, IntPtr timestamp);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void TriggerCapture();
}
