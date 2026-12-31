using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text.Json;

namespace PowerTray.Services;

public sealed record SiteOfProcess(int Process, string Site, string Page);

// Which site a process of a browser shows. Only the browser knows it, so a small extension tells it: the folder BrowserExtension.
// All of it stays in memory: where somebody was on the internet does not belong into a file.
public sealed class BrowserSites : IDisposable
{
    // The same number stands in the extension.
    public const int Port = 47621;
    private const int LargestMessage = 1 << 20, LongestName = 100;
    // The extension tells everything again every minute.
    private static readonly TimeSpan Remembered = TimeSpan.FromMinutes(3);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<(int Browser, int Page), (string Site, DateTimeOffset Told)> _sites = new();
    private readonly ConcurrentDictionary<(string App, string Site), double> _work = new();
    private HttpListener? _listener;

    public DateTimeOffset? Since { get; private set; }

    public void Update(bool isWanted, int port = Port)
    {
        if (isWanted == _listener is not null)
        {
            return;
        }

        if (!isWanted)
        {
            Dispose();
            return;
        }

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/sites/");
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            LogService.Error(ex, "Could not listen for the browser extension.");
            listener.Close();
            return;
        }

        _listener = listener;
        _ = ListenAsync(listener);
    }

    private async Task ListenAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            try
            {
                HttpListenerContext context = await listener.GetContextAsync().ConfigureAwait(false);
                using HttpListenerResponse response = context.Response;
                response.StatusCode = await ReceiveAsync(context.Request).ConfigureAwait(false) ? 204 : 403;
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or JsonException or InvalidOperationException)
            {
                // Turned off, or a message that is none of ours.
            }
        }
    }

    // Every page on the internet could send something here too: only an extension in a browser on this PC counts.
    private async Task<bool> ReceiveAsync(HttpListenerRequest request)
    {
        if (request.HttpMethod != "POST" || request.Headers["Origin"]?.StartsWith("chrome-extension://", StringComparison.Ordinal) != true || request.ContentLength64 is < 0 or > LargestMessage
            || TcpConnections.ReadAll().FirstOrDefault(connection => connection.Local.Equals(request.RemoteEndPoint) && connection.Remote.Equals(request.LocalEndPoint)) is not { } sender
            || ProcessReader.ReadImagePath(sender.ProcessId) is not { } path || !BrowserParts.IsBrowser(Path.GetFileNameWithoutExtension(path)))
        {
            return false;
        }

        SiteOfProcess[] sites = await JsonSerializer.DeserializeAsync<SiteOfProcess[]>(request.InputStream, Json).ConfigureAwait(false) ?? [];
        // A browser sends through a helper process that it started. Its pages are started by the browser itself.
        Add([sender.ProcessId, ProcessReader.ReadParentId(sender.ProcessId)], sites, DateTimeOffset.Now);
        return true;
    }

    public void Add(IEnumerable<int> browsers, IEnumerable<SiteOfProcess> sites, DateTimeOffset now)
    {
        (int Process, string Name)[] named = sites.Where(site => site is { Process: > 0, Site.Length: > 0 and <= LongestName, Page.Length: > 0 and <= LongestName })
            .GroupBy(site => site.Process).Select(process => (process.Key, NameOf([.. process]))).ToArray();
        foreach (int browser in browsers.Where(id => id > 0))
        {
            foreach ((int process, string name) in named)
            {
                _sites[(browser, process)] = (name, now);
            }
        }

        foreach ((int, int) old in _sites.Where(site => now - site.Value.Told > Remembered).Select(site => site.Key))
        {
            _sites.TryRemove(old, out _);
        }
    }

    // One process can hold several tabs of a site, or only a part of a page, mostly advertising.
    private static string NameOf(SiteOfProcess[] sites)
    {
        string[] pages = sites.Where(site => site.Site == site.Page).Select(site => site.Site).Distinct().Order(StringComparer.Ordinal).ToArray();
        return pages.Length > 0 ? List(pages) : $"{List([.. sites.Select(site => site.Site).Distinct().Order(StringComparer.Ordinal)])} in {List([.. sites.Select(site => site.Page).Distinct().Order(StringComparer.Ordinal)])}";

        static string List(string[] names) => names.Length <= 2 ? string.Join(", ", names) : $"{names[0]}, {names[1]} and {names.Length - 2} more";
    }

    public string Find(int browser, int page, DateTimeOffset now) => page > 0 && _sites.TryGetValue((browser, page), out var site) && now - site.Told <= Remembered ? site.Site : string.Empty;

    // Work: percent of the processor and the graphics, times seconds.
    public void Count(string app, string site, double work)
    {
        Since ??= DateTimeOffset.Now;
        _work.AddOrUpdate((app, site), work, (_, before) => before + work);
    }

    // The largest first, as a part of what all sites of this browser did.
    public IReadOnlyList<(string Site, double Share)> Largest(string app, int count)
    {
        KeyValuePair<(string App, string Site), double>[] own = _work.Where(entry => entry.Key.App.Equals(app, StringComparison.OrdinalIgnoreCase)).ToArray();
        double whole = own.Sum(entry => entry.Value);
        return whole <= 0 ? [] : own.OrderByDescending(entry => entry.Value).Take(count).Select(entry => (entry.Key.Site, entry.Value / whole)).Where(entry => entry.Item2 >= 0.01).ToArray();
    }

    public void Dispose()
    {
        _listener?.Close();
        _listener = null;
        _sites.Clear();
        _work.Clear();
        Since = null;
    }
}
