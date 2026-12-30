using System.Diagnostics;
using System.IO;
using Windows.Networking.Connectivity;

namespace PowerTray.Services;

// How much every app sent and received in a time, in megabytes. Windows counts this by itself all the time, also while PowerTray is closed, so asking costs next to nothing.
public static class AppNetworkUse
{
    private const string OtherName = "Other";

    // Takes a few seconds. By the name in the lists; findName knows the names by file name.
    public static async Task<IReadOnlyDictionary<string, double>> ReadAsync(DateTimeOffset start, DateTimeOffset end, Func<string, string?> findName)
    {
        var states = new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare };
        IReadOnlyList<AttributedNetworkUsage>[] networks = await Task.WhenAll(NetworkInformation.GetConnectionProfiles().Select(async network =>
        {
            try
            {
                return await network.GetAttributedNetworkUsageAsync(start, end, states);
            }
            catch (Exception ex) // One network that cannot be read does not hide the others.
            {
                LogService.Info($"Windows gave no network use for one network: {ex.Message}");
                return (IReadOnlyList<AttributedNetworkUsage>)[];
            }
        }));

        return await Task.Run(() => networks.SelectMany(uses => uses)
            .GroupBy(use => use.AttributionId, StringComparer.OrdinalIgnoreCase)
            .GroupBy(app => NameOf(app.Key, findName), app => app.Sum(use => (double)use.BytesReceived + use.BytesSent) / DiskAndNetwork.Megabyte, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => app.Sum(), StringComparer.OrdinalIgnoreCase));
    }

    // Windows gives the path of a program, the family name of a Store app, or its own words for its own parts.
    public static string NameOf(string id, Func<string, string?> findName)
    {
        if (id.StartsWith(@"\device\", StringComparison.OrdinalIgnoreCase))
        {
            string file = Path.GetFileNameWithoutExtension(id);
            return findName(file) ?? (KnownProcessNames.ByName.TryGetValue(file, out string? known) ? known : ReadProductName(@"\\?\GLOBALROOT" + id) ?? file);
        }

        int publisher = id.LastIndexOf('_');
        return id.Length == 0 ? OtherName
            : id.StartsWith("System", StringComparison.OrdinalIgnoreCase) ? "System"
            : publisher > 0 ? id[..publisher].Split('.')[^1] : id;
    }

    private static string? ReadProductName(string path)
    {
        try
        {
            FileVersionInfo version = FileVersionInfo.GetVersionInfo(path);
            return new[] { version.ProductName, version.FileDescription }.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))?.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) // Uninstalled by now.
        {
            return null;
        }
    }
}
