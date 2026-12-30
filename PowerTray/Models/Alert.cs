namespace PowerTray.Models;

// Question: asked before it runs. OpensDashboard: the main window comes first.
public sealed record AlertButton(string Text, string ToolTip, Action Run, bool OpensDashboard = false, string? Question = null);

// One line about an app, with one thing to do about it or why there is nothing to do.
public sealed record AlertApp(string Name, string Detail, AlertButton? Button = null, string Note = "");

// A notification with buttons, in a small window of our own: Windows' balloons cannot have any.
public sealed record Alert(string Title, string Message, TimeSpan ShownFor, IReadOnlyList<AlertButton> Buttons, IReadOnlyList<AlertApp>? Apps = null)
{
    // For the balloon and the log.
    public string PlainText => Apps is not { Count: > 0 } ? Message : $"{Message} Top: {string.Join(", ", Apps.Take(2).Select(app => app.Name))}.";
}
