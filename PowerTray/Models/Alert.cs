namespace PowerTray.Models;

// Question: asked before it runs. OpensDashboard: the main window comes first.
public sealed record AlertButton(string Text, string ToolTip, Action Run, bool OpensDashboard = false, string? Question = null);

// One line about an app, with one thing to do about it or why there is nothing to do.
public sealed record AlertApp(string Name, string Detail, AlertButton? Button = null, string Note = "");

// A notification with buttons, in a small window of our own: Windows' balloons cannot have any. IsUrgent: does not wait for the end of a film or game.
public sealed record Alert(string Title, string Message, TimeSpan ShownFor, IReadOnlyList<AlertButton> Buttons, IReadOnlyList<AlertApp>? Apps = null, bool IsUrgent = false)
{
    // What waited, as one alert: several cards at once would hide each other.
    public static Alert Combine(IReadOnlyList<(DateTime At, Alert Alert)> held, AlertButton showAll) => held.Count == 1 ? held[0].Alert
        : new("While you were in full screen", string.Join(Environment.NewLine, held.Select(item => $"{item.At:HH:mm}  {item.Alert.Title}")), TimeSpan.FromMinutes(1), [showAll]);

    // For the balloon and the log.
    public string PlainText => Apps is not { Count: > 0 } ? Message : $"{Message} Top: {string.Join(", ", Apps.Take(2).Select(app => app.Name))}.";
}
