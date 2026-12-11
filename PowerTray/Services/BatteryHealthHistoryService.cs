using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed record BatteryHealthPoint(DateTime Date, int FullChargeMilliWattHours, int DesignMilliWattHours, int? CycleCount)
{
    [JsonIgnore]
    public double HealthPercent => FullChargeMilliWattHours * 100d / DesignMilliWattHours;
}

// One battery capacity reading per day, kept so wear shows as a trend instead of a single number.
public sealed class BatteryHealthHistoryService
{
    private readonly string _path;
    private readonly object _sync = new();
    private List<BatteryHealthPoint>? _points;
    private string _trendText = string.Empty;

    public BatteryHealthHistoryService(string? path = null)
    {
        _path = path ?? Path.Combine(LogService.AppDataRoot, "battery-health.json");
    }

    public string TrendText
    {
        get
        {
            lock (_sync)
            {
                EnsureLoaded();
                return _trendText;
            }
        }
    }

    public void Record(BatteryHealthInfo health, DateTime today)
    {
        if (health.FullChargeCapacityMilliWattHours is not > 0 || health.DesignCapacityMilliWattHours is not > 0)
        {
            return;
        }

        lock (_sync)
        {
            EnsureLoaded();
            if (_points!.Count > 0 && _points[^1].Date >= today.Date)
            {
                return;
            }

            _points.Add(new BatteryHealthPoint(
                today.Date,
                health.FullChargeCapacityMilliWattHours.Value,
                health.DesignCapacityMilliWattHours.Value,
                health.CycleCount));
            _trendText = FormatTrend(_points);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                SettingsService.WriteAllTextAtomic(_path, JsonSerializer.Serialize(_points));
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Failed to save battery health history.");
            }
        }
    }

    public static string FormatTrend(IReadOnlyList<BatteryHealthPoint> points)
    {
        if (points.Count == 0)
        {
            return "Health history: no readings yet (one is saved per day).";
        }

        var lines = new List<string> { "Health history (last reading each month):" };
        lines.AddRange(points
            .GroupBy(point => (point.Date.Year, point.Date.Month))
            .Select(month => month.Last())
            .TakeLast(6)
            .Select(point => $"{point.Date:yyyy-MM}: {point.HealthPercent:N1}%" + (point.CycleCount is { } cycles ? $", {cycles:N0} cycles" : string.Empty)));

        if (points.Count > 1)
        {
            double change = points[^1].HealthPercent - points[0].HealthPercent;
            lines.Add($"Change since {points[0].Date:yyyy-MM-dd}: {change:+0.0;-0.0;0.0} pts");
        }

        return string.Join("\n", lines);
    }

    private void EnsureLoaded()
    {
        if (_points is not null)
        {
            return;
        }

        try
        {
            _points = File.Exists(_path)
                ? JsonSerializer.Deserialize<List<BatteryHealthPoint>>(File.ReadAllText(_path)) ?? []
                : [];
        }
        catch (Exception ex)
        {
            // Keep the unreadable file aside instead of overwriting the only copy of the history.
            LogService.Error(ex, "Failed to load battery health history; starting a new one.");
            _points = [];
            try
            {
                File.Move(_path, _path + ".bad", overwrite: true);
            }
            catch (Exception moveEx)
            {
                LogService.Error(moveEx, "Failed to set aside unreadable battery health history.");
            }
        }

        _trendText = FormatTrend(_points);
    }
}
