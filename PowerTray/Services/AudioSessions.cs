using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Programs that play or record sound right now. Slowing those down would make music, video and calls stutter.
public static class AudioSessions
{
    private const int AllDirections = 2;
    private const int ActiveDevices = 1;
    private const int InProcessServer = 1;
    private const int ActiveSession = 1;

    // Null when Windows does not say.
    public static IReadOnlySet<int>? GetActiveProcessIds()
    {
        try
        {
            var active = new HashSet<int>();
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.EnumAudioEndpoints(AllDirections, ActiveDevices, out IMMDeviceCollection devices);
            devices.GetCount(out int deviceCount);
            for (int i = 0; i < deviceCount; i++)
            {
                devices.Item(i, out IMMDevice device);
                Guid managerId = typeof(IAudioSessionManager2).GUID;
                device.Activate(managerId, InProcessServer, IntPtr.Zero, out object manager);
                ((IAudioSessionManager2)manager).GetSessionEnumerator(out IAudioSessionEnumerator sessions);
                sessions.GetCount(out int sessionCount);
                for (int j = 0; j < sessionCount; j++)
                {
                    sessions.GetSession(j, out IAudioSessionControl2 session);
                    session.GetState(out int state);
                    // The process number comes with a "success, but shared by several" code for some sessions, so no exception on that.
                    if (state == ActiveSession && session.GetProcessId(out int processId) >= 0)
                    {
                        active.Add(processId);
                    }
                }
            }

            return active;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            LogService.Info($"Windows does not say which programs play sound: {ex.Message}");
            return null;
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int direction, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(in Guid interfaceId, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    // The unused methods keep the order Windows expects.
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr sessionId, int flags, out IntPtr control);
        void GetSimpleAudioVolume(IntPtr sessionId, int flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName(out IntPtr name);
        void SetDisplayName(IntPtr name, in Guid context);
        void GetIconPath(out IntPtr path);
        void SetIconPath(IntPtr path, in Guid context);
        void GetGroupingParam(out Guid group);
        void SetGroupingParam(in Guid group, in Guid context);
        void RegisterAudioSessionNotification(IntPtr client);
        void UnregisterAudioSessionNotification(IntPtr client);
        void GetSessionIdentifier(out IntPtr id);
        void GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig]
        int GetProcessId(out int processId);
    }
}
