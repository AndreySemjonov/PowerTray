using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using PowerTray.Controls;
using PowerTray.Models;

namespace PowerTray.Services;

// A day or a week as one page for the browser: to keep, to print or to send. Everything is in the one file, it loads nothing.
public static class HtmlReport
{
    private const int ShownApps = 25, Width = 1000, Height = 140;

    // PowerTray's names come from other programs, so every text is encoded.
    public static string Build(string title, DateTimeOffset from, DateTimeOffset to, IReadOnlyList<LiveFact> facts, IReadOnlyList<LiveCard> cards, IReadOnlyList<AppUsageRow> apps, IReadOnlyList<GraphEvent> events)
    {
        var page = new StringBuilder($"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
            <title>PowerTray: {Text(title)}</title><style>{Style}</style></head><body>
            <h1>{Text(title)}</h1><p>{Text($"{from.LocalDateTime:f} - {to.LocalDateTime:f}, recorded by PowerTray")}</p>
            <dl>{string.Concat(facts.Select(fact => $"<div><dt>{Text(fact.Name)}</dt><dd>{Text(fact.Text)}</dd></div>"))}</dl>

            """);
        foreach (LiveCard card in cards)
        {
            page.AppendLine(Chart(card, from, to));
        }

        page.AppendLine("<section><h2>Apps</h2>");
        page.AppendLine(apps.Count == 0 ? "<p>No use by apps recorded in this time.</p>" : $"""
            <table><thead><tr><th>App</th><th>Battery</th><th>CPU</th><th>GPU</th><th>Memory</th><th>Disk</th><th>Busy</th></tr></thead><tbody>
            {string.Concat(apps.Take(ShownApps).Select(app => $"<tr>{string.Concat(new[] { app.Name, app.WattHoursText, app.CpuText, app.GpuText, app.MemoryText, app.DiskText, app.BusyText }.Select(cell => $"<td>{Text(cell)}</td>"))}</tr>\n"))}</tbody></table>
            <p>{(apps.Count > ShownApps ? $"The first {ShownApps} of {apps.Count}. " : "")}Battery use of an app is estimated from its CPU and GPU use. CPU and GPU are averages.</p>
            """);
        page.AppendLine("</section>");
        if (events.Count > 0)
        {
            page.AppendLine($"<section><h2>What happened</h2><ul>{string.Concat(events.Select(item => $"<li><time>{Text(item.At.LocalDateTime.ToString("ddd HH:mm"))}</time> {Text(item.Text)}</li>\n"))}</ul></section>");
        }

        return page.Append($"<div id=\"tip\" hidden></div><script>{Script}</script></body></html>").ToString();
    }

    private static string Chart(LiveCard card, DateTimeOffset from, DateTimeOffset to)
    {
        (double X, double Y, GraphPoint Point)[] points = card.Points.Where(point => point.Time >= from && point.Time <= to)
            .Select(point => (Math.Clamp((point.Time - from) / (to - from), 0, 1), point.Value is { } value ? 1 - Math.Clamp((value - card.Minimum) / Math.Max(1e-9, card.Maximum - card.Minimum), 0, 1) : 0, point)).ToArray();
        var line = new StringBuilder();
        bool isOpen = false;
        foreach ((double x, double y, GraphPoint point) in points)
        {
            if (point.Value is not null)
            {
                // A reading between two gaps would have no length otherwise.
                line.Append(CultureInfo.InvariantCulture, $"{(isOpen ? "L" : "M")}{x * Width:0.#} {y * Height:0.#}{(isOpen ? "" : "h.1")}");
            }

            isOpen = point.Value is not null;
        }

        int parts = to - from > TimeSpan.FromDays(2) ? (int)Math.Round((to - from).TotalDays) : 4;
        string format = to - from > TimeSpan.FromDays(2) ? "ddd d" : "HH:mm", hover = to - from > TimeSpan.FromDays(2) ? "ddd HH:mm" : "HH:mm";
        string data = JsonSerializer.Serialize(points.Where(point => point.Point.Value is not null).Select(point => new object[] { Math.Round(point.X, 4), Math.Round(point.Y, 4), $"{point.Point.Time.LocalDateTime.ToString(hover)}  {Value(point.Point.Value!.Value)}" }));
        return $"""
            <section><h2>{Text(card.Name)}</h2><p>{Text(string.Join(". ", new[] { card.ValueText, card.DetailText }.Where(text => text.Length > 0)))}</p>
            <div class="chart" data-points="{Text(data)}"><span class="top">{Text(Value(card.Maximum))}</span><span class="bottom">{Text(Value(card.Minimum))}</span>
            <svg viewBox="0 0 {Width} {Height}" preserveAspectRatio="none" role="img" aria-label="{Text($"{card.Name}: {card.ValueText}, {card.DetailText}")}"><path class="grid" d="M0 0H{Width}M0 {Height / 2}H{Width}M0 {Height}H{Width}"/><path class="line" d="{line}"/></svg><i hidden></i></div>
            <div class="axis">{string.Concat(Enumerable.Range(0, parts + 1).Select(part => $"<span>{Text((from + (to - from) * part / parts).LocalDateTime.ToString(format))}</span>"))}</div></section>
            """;

        string Value(double value) => value.ToString(card.Format) + card.Unit;
    }

    private static string Text(string text) => WebUtility.HtmlEncode(text);

    private const string Style = """
        :root{color-scheme:light dark;--page:#f9f9f9;--card:#fff;--ink:#191919;--soft:#666;--grid:#e7e7e7;--line:#257de0}
        @media (prefers-color-scheme:dark){:root{--page:#0b0b0b;--card:#191919;--ink:#efefef;--soft:#9c9c9c;--grid:#303030;--line:#338ced}}
        body{margin:0 auto;max-width:1000px;padding:24px 16px;background:var(--page);color:var(--ink);font:14px/1.5 "Segoe UI",system-ui,sans-serif}
        h1{font-size:24px;margin:0}h2{font-size:15px;margin:0}p{margin:0 0 8px;color:var(--soft)}
        section,dl{background:var(--card);border:1px solid var(--grid);border-radius:8px;padding:14px 16px;margin:14px 0;break-inside:avoid}
        dl{display:flex;flex-wrap:wrap;gap:10px 32px}dt{color:var(--soft);font-size:12px}dd{margin:0;font-size:17px;font-weight:600}
        .chart{position:relative;height:140px;margin:14px 0 8px 52px}svg{width:100%;height:100%;display:block;overflow:visible}
        path{fill:none;vector-effect:non-scaling-stroke}.grid{stroke:var(--grid)}.line{stroke:var(--line);stroke-width:2;stroke-linejoin:round;stroke-linecap:round}
        .top,.bottom{position:absolute;right:calc(100% + 8px);white-space:nowrap;font-size:11px;color:var(--soft)}.top{top:-8px}.bottom{bottom:-8px}
        .axis{margin-left:52px;display:flex;justify-content:space-between;font-size:11px;color:var(--soft)}
        i{position:absolute;width:10px;height:10px;margin:-5px;border-radius:50%;background:var(--line);box-shadow:0 0 0 2px var(--card);pointer-events:none}
        #tip{position:fixed;padding:3px 8px;border-radius:5px;background:var(--ink);color:var(--card);font-size:12px;pointer-events:none;white-space:pre;transform:translate(-50%,-140%)}
        table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums;margin:6px 0 8px}th,td{padding:4px 6px;text-align:right;border-bottom:1px solid var(--grid)}th{color:var(--soft);font-weight:400;font-size:12px}
        th:first-child,td:first-child{text-align:left;overflow-wrap:anywhere}ul{list-style:none;margin:6px 0 0;padding:0}time{color:var(--soft);margin-right:8px}[hidden]{display:none!important}
        @media (max-width:600px){th:nth-child(n+5),td:nth-child(n+5){display:none}}
        """;

    // The value below the mouse or finger.
    private const string Script = """
        const tip=document.getElementById('tip');
        for(const chart of document.querySelectorAll('.chart')){const points=JSON.parse(chart.dataset.points),dot=chart.querySelector('i');
        const hide=()=>{dot.hidden=tip.hidden=true};
        chart.onpointermove=e=>{if(!points.length)return;const box=chart.getBoundingClientRect(),x=(e.clientX-box.left)/box.width;
        const p=points.reduce((a,b)=>Math.abs(b[0]-x)<Math.abs(a[0]-x)?b:a);dot.hidden=tip.hidden=false;dot.style.left=p[0]*100+'%';dot.style.top=p[1]*100+'%';
        tip.textContent=p[2];tip.style.left=Math.min(innerWidth-70,Math.max(70,box.left+p[0]*box.width))+'px';tip.style.top=box.top+p[1]*box.height+'px'};
        chart.onpointerleave=hide;addEventListener('scroll',hide,{passive:true})}
        """;
}
