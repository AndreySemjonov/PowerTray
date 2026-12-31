using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace PowerTray.Services;

// Setup: where its setup file is, null when the release has none that can be checked. Sha256: what GitHub says about that file.
public sealed record NewVersion(Version Version, string? Setup = null, string Sha256 = "")
{
    public string Name => $"PowerTray {Version}";
}

// Asks GitHub for the newest release, and installs it when the user clicks. It sends nothing but the request itself.
public static class UpdateCheck
{
    public const string ReleasesPage = "https://github.com/AndreySemjonov/PowerTray/releases/latest";
    private const string LatestRelease = "https://api.github.com/repos/AndreySemjonov/PowerTray/releases/latest";
    private const string Downloads = "https://github.com/AndreySemjonov/PowerTray/releases/download/";
    private const string DigestKind = "sha256:";
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    public static Version CurrentVersion => typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0);

    // The newer version, or null when there is none.
    public static async Task<NewVersion?> FindNewerAsync()
    {
        using HttpClient client = Connect(TimeSpan.FromSeconds(15));
        return ParseNewer(await client.GetStringAsync(LatestRelease), CurrentVersion);
    }

    public static NewVersion? ParseNewer(string json, Version current)
    {
        using JsonDocument release = JsonDocument.Parse(json);
        string? tag = TextOf(release.RootElement, "tag_name");
        if (!Version.TryParse(tag?.TrimStart('v', 'V'), out Version? latest) || latest <= new Version(current.Major, current.Minor, Math.Max(0, current.Build)))
        {
            return null;
        }

        JsonElement setup = release.RootElement.TryGetProperty("assets", out JsonElement assets) ? assets.EnumerateArray().FirstOrDefault(file => TextOf(file, "name") is { } name && name.StartsWith("PowerTraySetup") && name.EndsWith(".exe")) : default;
        return setup.ValueKind == JsonValueKind.Object && TextOf(setup, "browser_download_url") is { } url && url.StartsWith(Downloads) && TextOf(setup, "digest") is { } digest && digest.StartsWith(DigestKind)
            ? new NewVersion(latest, url, digest[DigestKind.Length..]) : new NewVersion(latest);

        static string? TextOf(JsonElement element, string name) => element.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }

    // Downloads setup and starts it; Windows asks for an administrator. Close PowerTray when this returns: setup replaces it and starts the new one.
    public static async Task InstallAsync(NewVersion version)
    {
        if (version.Setup is null)
        {
            throw new InvalidOperationException("This version has no setup file that can be checked.");
        }

        // A new folder each time: setup runs as administrator and must not find a file that somebody put next to it before.
        string path = Path.Combine(Directory.CreateTempSubdirectory("PowerTrayUpdate").FullName, "PowerTraySetup.exe");
        using (HttpClient client = Connect(TimeSpan.FromMinutes(10)))
        await using (Stream download = await client.GetStreamAsync(version.Setup))
        {
            await SaveAsync(download, path);
        }

        // Kept open until setup runs: nobody can put another file there after the check.
        await using FileStream setup = OpenChecked(path, version.Sha256);
        using Process? process = await Task.Run(() => Process.Start(new ProcessStartInfo(path, "/SILENT /NORESTART /UPDATE=1") { UseShellExecute = true }));
        LogService.Info($"Setup of {version.Name} started.");
    }

    private static async Task SaveAsync(Stream download, string path)
    {
        await using FileStream file = File.Create(path);
        await download.CopyToAsync(file);
    }

    // Deletes a file that is not what GitHub described.
    public static FileStream OpenChecked(string path, string sha256)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Convert.ToHexString(SHA256.HashData(file)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            return file;
        }

        file.Dispose();
        File.Delete(path);
        throw new InvalidDataException("The downloaded file is not the one from the release, so it was deleted. Try again later.");
    }

    private static HttpClient Connect(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerTray"); // GitHub refuses requests without one.
        return client;
    }
}
