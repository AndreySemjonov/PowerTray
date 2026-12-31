namespace PowerTray.Models;

// One running process behind a name in the lists. Origin: the programs that started it, first one first.
public sealed record AppProcess(int Id, double CpuPercent, long MemoryBytes, DateTime Started, string Origin)
{
    // Set where it is shown with the app it was started in.
    public string Script { get; init; } = string.Empty;
    // Of a browser: what this process is for.
    public string Part { get; init; } = string.Empty;
    public string CpuText => $"{CpuPercent:N1}%";
    public string MemoryText => FormatMemory(MemoryBytes);
    public string OriginText => Origin.Length == 0 ? "Started by Windows or by you" : $"Started by {Origin}";
    public string StartedText => Started == default ? string.Empty : $"since {Started.ToString(Started.Date == DateTime.Today ? "HH:mm:ss" : "d MMM HH:mm")}";
    public string DetailText => $"{(Script.Length > 0 ? $"{Script}, " : "")}{(Part.Length > 0 ? $"{Part}, " : "")}PID {Id}{(StartedText.Length > 0 ? $", {StartedText}" : "")}";

    public static string FormatMemory(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N1} GB" : $"{bytes / (double)(1L << 20):N0} MB";
}
