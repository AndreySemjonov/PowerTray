using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PowerTray.Services;

// Which programs hold a file open, so that Windows does not delete or move it. Asks the "Restart Manager", which setups use for the same question.
public static class FileUsers
{
    private const int MoreData = 234;
    // shortcut: only this many files of a folder, ask for the rest in parts if somebody needs that.
    private const int MostFiles = 1000;

    // The file or folder somebody typed, pasted or dropped, without the quotes Explorer puts around it. Does not look whether it exists.
    public static string? PathIn(string text)
    {
        string path = text.Trim().Trim('"');
        return path.Length > 3 && Path.IsPathFullyQualified(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 ? path : null;
    }

    // Null when there is no such file. The name is the one Windows knows.
    public static IReadOnlyList<(int ProcessId, string Name)>? Find(string path)
    {
        string[] files = File.Exists(path) ? [path]
            : Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Take(MostFiles).ToArray()
            : [];
        if (files.Length == 0)
        {
            return Directory.Exists(path) ? [] : null;
        }

        Check(RmStartSession(out uint session, 0, new StringBuilder(33)));
        try
        {
            Check(RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero));
            User[] users = [];
            uint count = 0, reasons = 0;
            int result;
            // More can come between the two questions.
            while ((result = RmGetList(session, out uint needed, ref count, users, ref reasons)) == MoreData)
            {
                users = new User[needed + 4];
                count = (uint)users.Length;
            }

            Check(result);
            return users.Take((int)count).Select(user => (user.ProcessId, user.Name)).DistinctBy(user => user.ProcessId).ToArray();
        }
        finally
        {
            _ = RmEndSession(session);
        }

        static void Check(int result)
        {
            if (result != 0)
            {
                throw new Win32Exception(result);
            }
        }
    }

    // RM_PROCESS_INFO
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct User
    {
        public int ProcessId;
        public long Started;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string Service;
        public int Kind;
        public uint Status;
        public uint Session;
        public int CanRestart;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[] files, uint processCount, IntPtr processes, uint serviceCount, IntPtr services);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] User[] users, ref uint reasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);
}
