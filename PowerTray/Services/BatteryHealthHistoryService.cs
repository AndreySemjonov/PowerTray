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
    private IReadOnlyList<BatteryHealthPoint> _snapshot = [];
    private string _trendText = string.Empty;

    public BatteryHealthHistoryService(string? path = null)
    {
        _path = path ?? Path.Combine(LogService.AppDataRoot, "battery-health.json");
    }

    // A new list only when a reading is added, so a chart bound to it redraws only then.
    public IReadOnlyList<BatteryHealthPoint> Points
    {
        get
        {
            lock (_sync)
            {
                EnsureLoaded();
                return _snapshot;
            }
        }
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
            if (_points!.Any(point => point.Date == today.Date))
            {
                return;
            }

            _points!.Add(new BatteryHealthPoint(
                today.Date,
                health.FullChargeCapacityMilliWattHours.Value,
                health.DesignCapacityMilliWattHours.Value,
                health.CycleCount));
            _points.Sort((left, right) => left.Date.CompareTo(right.Date));
            Refresh();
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
            return "No wear history yet: one reading is saved per day.";
        }

        BatteryHealthPoint first = points[0];
        BatteryHealthPoint last = points[^1];
        if (points.Count == 1)
        {
            return $"First reading {first.Date:yyyy-MM-dd}: {first.HealthPercent:N1}%. The chart fills in as daily readings are saved.";
        }

        double change = last.HealthPercent - first.HealthPercent;
        return $"{first.HealthPercent:N1}% on {first.Date:yyyy-MM-dd}, {last.HealthPercent:N1}% on {last.Date:yyyy-MM-dd} ({change:+0.0;-0.0;0.0} pts)";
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

        Refresh();
    }

    private void Refresh()
    {
        // Readings saved while the clock was wrong stay in the file but not in the chart: deleting "future" dates
        // would erase real history if the clock is ever set back instead.
        _snapshot = _points!.Where(point => point.Date <= DateTime.Today).ToArray();
        _trendText = FormatTrend(_snapshot);
    }
}
