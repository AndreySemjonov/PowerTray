using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PowerTray.Services;

public sealed record FolderSnapshot(DateTimeOffset At, Dictionary<string, long> Sizes);
// What is in this folder without the folders that have their own line.
public sealed record FolderGrowth(string Path, long Size, long? Grew);

// How large the folders of the drives are, now and earlier. For "what filled my drive?".
public sealed class FolderSizes(string path)
{
    private const int Depth = 5; // Deep enough for AppData\Local\<app>.
    private const long LeastKept = 50L << 20, LeastSize = 1L << 30, LeastGrowth = 100L << 20;
    private const FileAttributes OnlyInTheCloud = (FileAttributes)0x400000 | FileAttributes.Offline;
    private static readonly TimeSpan Between = TimeSpan.FromDays(6), Kept = TimeSpan.FromDays(60), Compared = TimeSpan.FromDays(35);
    private readonly object _sync = new();
    private List<FolderSnapshot>? _snapshots;
    private Task? _measuring;

    public FolderSnapshot? Newest => Load().LastOrDefault();
    public bool IsMeasuring => _measuring is { IsCompleted: false };

    // On its own thread. In the background: Windows then gives everything else the drive first.
    public Task MeasureAsync(bool inBackground)
    {
        lock (_sync)
        {
            if (IsMeasuring)
            {
                return _measuring!;
            }

            var done = new TaskCompletionSource();
            var thread = new Thread(() =>
            {
                if (inBackground)
                {
                    SetThreadPriority(GetCurrentThread(), BackgroundBegin);
                }

                try
                {
                    var sizes = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    foreach (DriveInfo drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
                    {
                        Measure(drive.Name, sizes, inBackground ? 1 : Math.Min(6, Environment.ProcessorCount));
                    }

                    Add(new FolderSnapshot(DateTimeOffset.Now, new(sizes, StringComparer.OrdinalIgnoreCase)));
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            }) { IsBackground = true, Name = "Folder sizes" };
            thread.Start();
            return _measuring = done.Task;
        }
    }

    // Several folders at the same time: most of it is waiting for the drive.
    public static void Measure(string root, ConcurrentDictionary<string, long> sizes, int threads) =>
        Walk(root, 0, sizes, threads > 1 ? new ParallelOptions { TaskScheduler = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, threads).ConcurrentScheduler } : null);

    private static long Walk(string folder, int level, ConcurrentDictionary<string, long> sizes, ParallelOptions? together)
    {
        // Its files are counted in the other Windows folders too: they are the same ones on the drive.
        if (folder.EndsWith(@"\Windows\WinSxS", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        long total = 0;
        var children = new List<string>();
        try
        {
            var entries = new FileSystemEnumerable<(string? Folder, long Size)>(folder, (ref FileSystemEntry entry) =>
                entry.IsDirectory ? (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ? null : entry.ToFullPath(), 0) : (null, (entry.Attributes & OnlyInTheCloud) != 0 ? 0 : entry.Length),
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true });
            foreach ((string? child, long size) in entries)
            {
                total += size;
                if (child is not null)
                {
                    children.Add(child);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // Deleted meanwhile, or not for this user.
        {
        }

        if (together is not null && level <= Depth && children.Count > 1)
        {
            Parallel.ForEach(children, together, child => Interlocked.Add(ref total, Walk(child, level + 1, sizes, together)));
        }
        else
        {
            foreach (string child in children)
            {
                total += Walk(child, level + 1, sizes, together);
            }
        }

        if (level <= Depth && total >= LeastKept)
        {
            sizes[folder] = total;
        }

        return total;
    }

    // What to compare the newest one with: about a month ago, or the oldest there is.
    public FolderSnapshot? Before => FindBefore(Load());

    public static FolderSnapshot? FindBefore(IReadOnlyList<FolderSnapshot> snapshots) =>
        snapshots.Count < 2 ? null : snapshots.SkipLast(1).FirstOrDefault(snapshot => snapshots[^1].At - snapshot.At <= Compared) ?? snapshots[^2];

    // Every byte is in one line only: large folders and those that changed, each without its own large ones.
    public static IReadOnlyList<FolderGrowth> Describe(IReadOnlyDictionary<string, long> now, IReadOnlyDictionary<string, long>? before)
    {
        var lines = new List<FolderGrowth>();
        ILookup<string?, string> children = now.Keys.Union(before?.Keys ?? [], StringComparer.OrdinalIgnoreCase).ToLookup(folder => Path.GetDirectoryName(folder), StringComparer.OrdinalIgnoreCase);
        foreach (string root in children[null])
        {
            Add(root);
        }

        return lines.OrderByDescending(line => Math.Max(0, line.Grew ?? 0)).ThenByDescending(line => line.Size).ToArray();

        long SizeOf(string folder) => now.GetValueOrDefault(folder);
        long GrowthOf(string folder) => before is null ? 0 : SizeOf(folder) - before.GetValueOrDefault(folder);
        bool IsLarge(long size, long growth) => size >= LeastSize || Math.Abs(growth) >= LeastGrowth;

        void Add(string folder)
        {
            (long size, long growth) = (SizeOf(folder), GrowthOf(folder));
            foreach (string child in children[folder].Where(child => IsLarge(SizeOf(child), GrowthOf(child))))
            {
                size -= SizeOf(child);
                growth -= GrowthOf(child);
                Add(child);
            }

            if (IsLarge(size, growth))
            {
                lines.Add(new FolderGrowth(folder, size, before is null ? null : growth));
            }
        }
    }

    // One per week is enough, and the newest one. The oldest stays as long as there is no other to compare with.
    public static List<FolderSnapshot> Thin(IEnumerable<FolderSnapshot> snapshots)
    {
        FolderSnapshot[] all = snapshots.OrderBy(snapshot => snapshot.At).ToArray();
        var kept = new List<FolderSnapshot>();
        foreach (FolderSnapshot snapshot in all.Where((snapshot, i) => i >= all.Length - 2 || all[^1].At - snapshot.At <= Kept))
        {
            if (kept.Count == 0 || snapshot == all[^1] || snapshot.At - kept[^1].At >= Between)
            {
                kept.Add(snapshot);
            }
        }

        return kept;
    }

    private void Add(FolderSnapshot snapshot)
    {
        List<FolderSnapshot> kept = Thin(Load().Append(snapshot));
        lock (_sync)
        {
            _snapshots = kept;
            SettingsService.WriteAllTextAtomic(path, JsonSerializer.Serialize(kept));
        }
    }

    private List<FolderSnapshot> Load()
    {
        lock (_sync)
        {
            if (_snapshots is null)
            {
                try
                {
                    _snapshots = File.Exists(path) ? JsonSerializer.Deserialize<List<FolderSnapshot>>(File.ReadAllText(path)) ?? [] : [];
                    _snapshots = _snapshots.Where(snapshot => snapshot.Sizes is not null).Select(snapshot => snapshot with { Sizes = new(snapshot.Sizes, StringComparer.OrdinalIgnoreCase) }).ToList();
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    LogService.Error(ex, "Could not read the folder sizes.");
                    _snapshots = [];
                }
            }

            return _snapshots;
        }
    }

    private const int BackgroundBegin = 0x10000;

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadPriority(nint thread, int priority);
}
