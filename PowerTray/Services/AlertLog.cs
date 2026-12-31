namespace PowerTray.Services;

public sealed record PastAlert(DateTimeOffset At, string Title, string Text);

// What PowerTray told by itself, for whoever missed it. A second one holds what only marks the graphs.
public sealed class AlertLog(string path, int kept = 100)
{
    private readonly JsonLinesFile<PastAlert> _file = new(path);
    private List<PastAlert>? _alerts;

    public IReadOnlyList<PastAlert> NewestFirst => Load().AsEnumerable().Reverse().ToArray();

    public void Add(PastAlert alert)
    {
        List<PastAlert> alerts = Load();
        alerts.Add(alert);
        alerts.RemoveRange(0, Math.Max(0, alerts.Count - kept));
        try
        {
            _file.Append([alert], alerts);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            LogService.Error(ex, "Could not save the list of alerts.");
        }
    }

    private List<PastAlert> Load()
    {
        if (_alerts is null)
        {
            try
            {
                _alerts = _file.Load().Where(alert => alert.Text is not null).TakeLast(kept).ToList();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                LogService.Error(ex, "Could not read the list of alerts.");
                _alerts = [];
            }
        }

        return _alerts;
    }
}
