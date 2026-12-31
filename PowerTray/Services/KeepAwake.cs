using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerTray.Services;

// Keeps the PC from falling asleep by itself; the screen may turn off. Windows ends it when the user puts the PC to sleep or closes the lid.
public sealed class KeepAwake(string reason) : IDisposable
{
    private const int SystemRequired = 1, ExecutionRequired = 3; // The second one is for PCs with Modern Standby: there programs stop when the screen turns off.
    private const uint SimpleReason = 1;
    private SafeFileHandle? _request;

    public void Set(bool isOn)
    {
        if (isOn == _request is not null)
        {
            return;
        }

        if (!isOn)
        {
            Dispose();
            return;
        }

        var context = new ReasonContext { Flags = SimpleReason, Reason = reason };
        SafeFileHandle request = PowerCreateRequest(ref context);
        if (request.IsInvalid || !PowerSetRequest(request, SystemRequired) | !PowerSetRequest(request, ExecutionRequired))
        {
            LogService.Info($"Windows did not promise to stay awake: {new Win32Exception().Message}");
        }

        _request = request;
    }

    // Closing the handle ends the requests.
    public void Dispose()
    {
        _request?.Dispose();
        _request = null;
    }

    // The size with all of the union that Windows has here.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Size = 32)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, int type);
}
