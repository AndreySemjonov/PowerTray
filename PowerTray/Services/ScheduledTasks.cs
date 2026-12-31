using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace PowerTray.Services;

public sealed record WakeTask(string Path, bool MayWake, DateTime? NextRun);

// Scheduled tasks that start something with Windows or when you sign in, which Task Manager does not show, and those that may wake the PC.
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
    private static IReadOnlyList<WakeTask> _waking = [];
    private static DateTimeOffset _wakingRead;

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
                Walk((object)Connect().GetFolder("\\"), false, task =>
                {
                    if (Parse((string)task.Path, (string)task.Xml, (bool)task.Enabled, me.User!.Value, me.Name) is { } app)
                    {
                        apps.Add(app);
                    }
                });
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

    // Also those of Windows itself. turnedOff: tasks that may not wake the PC because the user said so, to be able to undo it.
    public static IReadOnlyList<WakeTask> ReadWaking(IReadOnlyCollection<string> turnedOff)
    {
        lock (Sync)
        {
            if ((DateTimeOffset.Now - _wakingRead).Duration() < MaxAge)
            {
                return _waking;
            }

            var tasks = new List<WakeTask>();
            try
            {
                Walk((object)Connect().GetFolder("\\"), true, task =>
                {
                    // A task that is off never runs.
                    if (!(bool)task.Enabled)
                    {
                        return;
                    }

                    string path = (string)task.Path;
                    bool mayWake = MayWake((string)task.Xml);
                    if (mayWake || turnedOff.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        var next = (DateTime)task.NextRunTime;
                        tasks.Add(new WakeTask(path, mayWake, next > DateTime.Now ? next : null));
                    }
                });
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or System.IO.IOException)
            {
                LogService.Error(ex, "Could not read the scheduled tasks.");
            }

            (_waking, _wakingRead) = (tasks, DateTimeOffset.Now);
            return tasks;
        }
    }

    public static bool MayWake(string xml)
    {
        XElement task = XElement.Parse(xml);
        XNamespace ns = task.Name.Namespace;
        return (string?)task.Element(ns + "Settings")?.Element(ns + "WakeToRun") == "true";
    }

    // The task itself stays: it runs when the PC is awake.
    public static void SetMayWake(string path, bool mayWake)
    {
        const int update = 4;
        try
        {
            dynamic folder = Connect().GetFolder("\\");
            dynamic definition = folder.GetTask(path).Definition;
            definition.Settings.WakeToRun = mayWake;
            folder.RegisterTaskDefinition(path, definition, update, null, null, definition.Principal.LogonType, null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException) // The second one when it runs with a password, which only the user knows.
        {
            throw new InvalidOperationException("Windows does not let PowerTray change this task. Open it in Windows' Task Scheduler: Conditions > Wake the computer to run this task.");
        }
        finally
        {
            lock (Sync)
            {
                _wakingRead = default;
            }
        }
    }

    private static void Walk(dynamic folder, bool withWindows, Action<dynamic> use)
    {
        foreach (dynamic task in folder.GetTasks(WithHidden))
        {
            try
            {
                use(task);
            }
            catch (Exception ex) when (ex is COMException or System.IO.IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                // A broken task does not hide the others.
            }
        }

        foreach (dynamic child in folder.GetFolders(0))
        {
            if (withWindows || !((string)child.Path).Equals(WindowsFolder, StringComparison.OrdinalIgnoreCase))
            {
                Walk(child, withWindows, use);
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
