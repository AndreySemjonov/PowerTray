using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerTray.Services;

public sealed record WindowsServiceInfo(string Id, string Name, int State, string Start, int ProcessId, bool AcceptsStop)
{
    public bool IsRunning => State == 4;
    public bool CanStart => State == 1 && Start != "Disabled";
    public bool CanStop => IsRunning && AcceptsStop;
    public string StateText => State switch { 1 => "Stopped", 2 => "Starting", 3 => "Stopping", 4 => "Running", 5 => "Resuming", 6 => "Pausing", _ => "Paused" };
}

public static class WindowsServices
{
    public static IReadOnlyList<WindowsServiceInfo> ReadAll()
    {
        const int enumerate = 4, win32Services = 0x30, allStates = 3, rowSize = 56, acceptsStop = 1;
        IntPtr manager = OpenSCManager(null, null, enumerate);
        if (manager == IntPtr.Zero)
        {
            return [];
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int resume = 0;
            _ = EnumServicesStatusEx(manager, 0, win32Services, allStates, IntPtr.Zero, 0, out int needed, out _, ref resume, null);
            // Some room for a service that appears in between.
            int size = needed + 8192;
            buffer = Marshal.AllocHGlobal(size);
            resume = 0;
            if (!EnumServicesStatusEx(manager, 0, win32Services, allStates, buffer, size, out _, out int count, ref resume, null))
            {
                return [];
            }

            using RegistryKey? services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            return Enumerable.Range(0, count).Select(i =>
            {
                // ENUM_SERVICE_STATUS_PROCESS, 64-bit layout.
                IntPtr row = buffer + i * rowSize;
                string id = Marshal.PtrToStringUni(Marshal.ReadIntPtr(row)) ?? string.Empty;
                return new WindowsServiceInfo(id, Marshal.PtrToStringUni(Marshal.ReadIntPtr(row, 8)) ?? id, Marshal.ReadInt32(row, 20), ReadStart(services, id), Marshal.ReadInt32(row, 44), (Marshal.ReadInt32(row, 24) & acceptsStop) != 0);
            }).ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
    }

    // Windows asks for an administrator. Returns what went wrong, or null.
    public static async Task<string?> SwitchAsync(WindowsServiceInfo service, bool start)
    {
        ProcessStartInfo command = BuildCommand(service.Id, start);
        command.Verb = "runas";
        try
        {
            using Process? process = Process.Start(command);
            if (process is null)
            {
                return "Windows did not start the command.";
            }

            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? null : new Win32Exception(process.ExitCode).Message;
        }
        catch (Win32Exception ex) // Also when the question is answered with No.
        {
            return ex.Message;
        }
    }

    // sc.exe asks nothing back; its exit code is the error number of Windows.
    public static ProcessStartInfo BuildCommand(string id, bool start) =>
        new(Path.Combine(Environment.SystemDirectory, "sc.exe"), [start ? "start" : "stop", id]) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };

    private static string ReadStart(RegistryKey? services, string id)
    {
        try
        {
            using RegistryKey? key = services?.OpenSubKey(id);
            return key?.GetValue("Start") switch
            {
                2 => key.GetValue("DelayedAutostart") is 1 ? "Automatic, later" : "Automatic",
                3 => "When needed",
                4 => "Disabled",
                _ => string.Empty
            };
        }
        catch (System.Security.SecurityException)
        {
            return string.Empty;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
    private static extern IntPtr OpenSCManager(string? machine, string? database, int access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumServicesStatusExW")]
    private static extern bool EnumServicesStatusEx(IntPtr manager, int infoLevel, int type, int state, IntPtr buffer, int size, out int needed, out int count, ref int resume, string? group);

    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
