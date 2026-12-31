using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PowerTray.Models;

namespace PowerTray.Services;

// Programs that started and ended while somebody looked: how often, and which process keeps starting them. The file name of the starter helps when it is gone too.
public sealed record ProgramStart(string Name, int StarterId, string StarterName, int Count, double CpuSeconds, double Seconds);

// Many tools live too short for the process list. Windows tells administrators of every start and end, so the helper service listens, and only while somebody asks.
public sealed class ProgramStarts : IDisposable
{
    private const ushort Started = 1, Ended = 2;
    private const int Remembered = 20_000, SentPrograms = 200;
    private const string SessionName = "PowerTray program starts";
    private static readonly Guid WindowsKernelProcess = new("22fb2cd6-0e7b-422b-a0c7-2fad1fd0e716");
    private static readonly TimeSpan KeepListening = TimeSpan.FromSeconds(20);
    // A script that lives longer is worth naming itself; before that, whoever started it.
    private static readonly TimeSpan ShortLived = TimeSpan.FromSeconds(10);
    private static readonly object Sync = new();
    private static ProgramStarts? _shared;
    private static System.Threading.Timer? _stopTimer;

    // By the number that Windows never uses again until it restarts.
    private readonly Dictionary<long, Run> _runs = [];
    private readonly Queue<long> _order = new();
    private readonly double _cyclesPerSecond;
    private readonly DateTimeOffset _listeningSince = DateTimeOffset.Now;
    private readonly EventSession? _session;

    // Without a provider it only takes what is given to Add.
    public ProgramStarts(Guid? provider, double cyclesPerSecond)
    {
        const ulong processes = 0x10;
        _cyclesPerSecond = cyclesPerSecond;
        _session = provider is { } id ? new EventSession(SessionName, OnEvent, id, processes) : null;
    }

    public static ProgramStarts Listen() => new(WindowsKernelProcess, ReadCyclesPerSecond());

    // For the helper service: starts to listen with the first question and stops when nobody asked for a while.
    public static CommandResult Read()
    {
        lock (Sync)
        {
            try
            {
                _shared ??= Listen();
                _stopTimer ??= new System.Threading.Timer(_ => StopShared());
                _stopTimer.Change(KeepListening, Timeout.InfiniteTimeSpan);
                return new CommandResult { Success = true, StandardOutput = Format(DateTimeOffset.Now - _shared._listeningSince, _shared.Summarize().Take(SentPrograms)) };
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Could not listen to the starts of programs.");
                return new CommandResult { Success = false, ExitCode = -1, Message = ex.Message };
            }
        }
    }

    public static void StopShared()
    {
        lock (Sync)
        {
            _shared?.Dispose();
            _shared = null;
        }
    }

    // The data of one event, in the layout of Windows 10 1903 and newer: each number has a fixed place, only the user before the file name has not.
    public void Add(ushort id, byte version, byte[] data)
    {
        lock (_runs)
        {
            if (id == Started && version >= 3 && data.Length > 56)
            {
                int name = 48 + 8 + 4 * data[49];
                _runs[BitConverter.ToInt64(data, 4)] = new Run(FileName(data, name), BitConverter.ToInt32(data, 20), BitConverter.ToInt64(data, 24), DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 12)));
                _order.Enqueue(BitConverter.ToInt64(data, 4));
                if (_order.Count > Remembered)
                {
                    _runs.Remove(_order.Dequeue());
                }
            }
            else if (id == Ended && version >= 2 && data.Length >= 64 && _runs.TryGetValue(BitConverter.ToInt64(data, 4), out Run? run))
            {
                run.Length = DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 20)) - run.At;
                run.CpuSeconds = BitConverter.ToInt64(data, 56) / _cyclesPerSecond;
            }
        }
    }

    // The ones that cost most first.
    public IReadOnlyList<ProgramStart> Summarize()
    {
        lock (_runs)
        {
            return _runs.Values.Where(run => run.Length.HasValue)
                .Select(run => (Run: run, Starter: StarterOf(run)))
                .GroupBy(item => (item.Run.Name, item.Starter))
                .Select(group => new ProgramStart(group.Key.Name, group.Key.Starter.Id, group.Key.Starter.Name, group.Count(), group.Sum(item => item.Run.CpuSeconds), group.Average(item => item.Run.Length!.Value.TotalSeconds)))
                .OrderByDescending(program => program.CpuSeconds).ThenByDescending(program => program.Count).ToArray();
        }
    }

    public void Dispose() => _session?.Dispose();

    // The first line: for how many seconds it listens. Then one line per program.
    public static string Format(TimeSpan listening, IEnumerable<ProgramStart> programs) => string.Join('\n', programs
        .Select(program => string.Create(CultureInfo.InvariantCulture, $"{program.Count}|{program.CpuSeconds:0.####}|{program.Seconds:0.###}|{program.StarterId}|{program.StarterName}|{program.Name}"))
        .Prepend(string.Create(CultureInfo.InvariantCulture, $"{listening.TotalSeconds:0}")));

    public static (TimeSpan Listening, IReadOnlyList<ProgramStart> Programs) Parse(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.TrimEntries);
        var programs = new List<ProgramStart>();
        foreach (string[] parts in lines.Skip(1).Select(line => line.Split('|')))
        {
            if (parts.Length == 6 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int count) && Number(parts[1]) is { } cpu && Number(parts[2]) is { } seconds && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int starter))
            {
                programs.Add(new ProgramStart(parts[5], starter, parts[4], count, cpu, seconds));
            }
        }

        return (TimeSpan.FromSeconds(Number(lines[0]) ?? 0), programs);

        static double? Number(string value) => double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) ? number : null;
    }

    private (int Id, string Name) StarterOf(Run run)
    {
        while (_runs.TryGetValue(run.StarterNumber, out Run? starter))
        {
            if (starter.Length is not { } length || length >= ShortLived)
            {
                return (run.StarterId, starter.Name);
            }

            run = starter;
        }

        return (run.StarterId, string.Empty);
    }

    // Only the name of the file: it comes with the whole path.
    private static string FileName(byte[] data, int start)
    {
        int end = start;
        while (end + 1 < data.Length && (data[end] | data[end + 1]) != 0)
        {
            end += 2;
        }

        string path = end > start ? Encoding.Unicode.GetString(data, start, end - start) : string.Empty;
        return path[(path.LastIndexOf('\\') + 1)..];
    }

    private void OnEvent(IntPtr record)
    {
        // EVENT_RECORD, 64-bit layout.
        const int id = 40, version = 42, dataLength = 86, dataPlace = 96;
        if ((ushort)Marshal.ReadInt16(record, id) is Started or Ended)
        {
            var data = new byte[(ushort)Marshal.ReadInt16(record, dataLength)];
            Marshal.Copy(Marshal.ReadIntPtr(record, dataPlace), data, 0, data.Length);
            Add((ushort)Marshal.ReadInt16(record, id), Marshal.ReadByte(record, version), data);
        }
    }

    // Windows counts the work of a process in ticks of the processor's own clock, which runs at its named speed whatever the real one is.
    private static double ReadCyclesPerSecond() =>
        (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null) as int? ?? 2500) * 1e6;

    private sealed record Run(string Name, int StarterId, long StarterNumber, DateTime At)
    {
        public TimeSpan? Length { get; set; }
        public double CpuSeconds { get; set; }
    }
}
