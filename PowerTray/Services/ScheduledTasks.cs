using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace PowerTray.Services;

// Scheduled tasks that start something with Windows or when you sign in. Task Manager does not show them.
public static class ScheduledTasks
{
    public const string Source = "Scheduled task";
    // Windows has over 200 tasks of its own there.
    private const string WindowsFolder = @"\Microsoft";
    private const int WithHidden = 1;
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
    private static readonly object Sync = new();
    private static IReadOnlyList<StartupApp> _apps = [];
    private static DateTimeOffset _read;

    // The list refreshes every few seconds and Windows needs a moment for each task, so the answer is kept a little.
    public static IReadOnlyList<StartupApp> ReadAll()
    {
        lock (Sync)
        {
            if ((DateTimeOffset.Now - _read).Duration() < MaxAge)
            {
                return _apps;
            }

            var apps = new List<StartupApp>();
            try
            {
                using var me = WindowsIdentity.GetCurrent();
                Read(Connect().GetFolder("\\"), me, apps);
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or System.IO.IOException)
            {
                LogService.Error(ex, "Could not read the scheduled tasks.");
            }

            (_apps, _read) = (apps, DateTimeOffset.Now);
            return apps;
        }
    }

    // Takes effect at the next start; what runs now keeps running.
    public static void Switch(string path, bool isOn)
    {
        try
        {
            Connect().GetFolder("\\").GetTask(path).Enabled = isOn;
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Only an administrator can change this task. Open it in Windows' Task Scheduler.");
        }
        finally
        {
            lock (Sync)
            {
                _read = default;
            }
        }
    }

    // Null when it does not start with Windows or at sign-in.
    public static StartupApp? Parse(string path, string xml, bool isOn, string userSid, string userName)
    {
        XElement task = XElement.Parse(xml);
        XNamespace ns = task.Name.Namespace;
        bool starts = task.Element(ns + "Triggers")?.Elements()
            .Any(trigger => (trigger.Name == ns + "LogonTrigger" || trigger.Name == ns + "BootTrigger") && (string?)trigger.Element(ns + "Enabled") != "false") == true;
        if (!starts)
        {
            return null;
        }

        string? user = (string?)task.Descendants(ns + "Principal").FirstOrDefault()?.Element(ns + "UserId");
        bool isMine = userSid.Equals(user, StringComparison.OrdinalIgnoreCase) || userName.Equals(user, StringComparison.OrdinalIgnoreCase);
        // Only the program: its arguments can hold passwords.
        string command = (string?)task.Descendants(ns + "Exec").FirstOrDefault()?.Element(ns + "Command") ?? string.Empty;
        return new StartupApp(path[(path.LastIndexOf('\\') + 1)..], Environment.ExpandEnvironmentVariables(command).Trim('"', ' '), Source, !isMine, isOn, string.Empty, path);
    }

    private static void Read(dynamic folder, WindowsIdentity me, List<StartupApp> apps)
    {
        foreach (dynamic task in folder.GetTasks(WithHidden))
        {
            try
            {
                if (Parse((string)task.Path, (string)task.Xml, (bool)task.Enabled, me.User!.Value, me.Name) is { } app)
                {
                    apps.Add(app);
                }
            }
            catch (Exception ex) when (ex is COMException or System.IO.IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                // A broken task does not hide the others.
            }
        }

        foreach (dynamic child in folder.GetFolders(0))
        {
            if (!((string)child.Path).Equals(WindowsFolder, StringComparison.OrdinalIgnoreCase))
            {
                Read(child, me, apps);
            }
        }
    }

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service;
    }
}
