using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SharpFAI.Player.AudioOutput;

[SupportedOSPlatform("windows")]
internal static class WindowsAudioEndpoint
{
    private const int NotFound = unchecked((int)0x80070490);

    // OpenAL Soft's WASAPI backend opens the default multimedia render endpoint.
    internal static bool TryGetDefault(out string? id)
    {
        id = null;
        DeviceEnumerator? enumerator = null;
        Device? device = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), throwOnError: true)!;
            enumerator = (DeviceEnumerator)Activator.CreateInstance(type)!;
            int result = enumerator.GetDefaultAudioEndpoint(0, 1, out device); // eRender, eMultimedia
            return result == NotFound || (result == 0 && device!.GetId(out id) == 0);
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DeviceEnumerator
    {
        void EnumAudioEndpoints(); // Unused vtable slot.
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out Device? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Device
    {
        void Activate(); // Unused vtable slots.
        void OpenPropertyStore();
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
}
