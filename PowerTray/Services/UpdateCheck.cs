using System.Net.Http;
using System.Text.Json;

namespace PowerTray.Services;

// Asks GitHub for the newest release. It sends nothing but the request itself.
public static class UpdateCheck
{
    public const string ReleasesPage = "https://github.com/AndreySemjonov/PowerTray/releases/latest";
    private const string LatestRelease = "https://api.github.com/repos/AndreySemjonov/PowerTray/releases/latest";
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    public static Version CurrentVersion => typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0);

    // The newer version, or null when there is none.
    public static async Task<Version?> FindNewerAsync()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerTray"); // GitHub refuses requests without one.
        return ParseNewer(await client.GetStringAsync(LatestRelease), CurrentVersion);
    }

    public static Version? ParseNewer(string json, Version current)
    {
        using JsonDocument release = JsonDocument.Parse(json);
        string? tag = release.RootElement.TryGetProperty("tag_name", out JsonElement name) ? name.GetString() : null;
        return Version.TryParse(tag?.TrimStart('v', 'V'), out Version? latest) && latest > new Version(current.Major, current.Minor, Math.Max(0, current.Build)) ? latest : null;
    }
}
