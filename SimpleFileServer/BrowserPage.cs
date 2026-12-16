using System;
using System.Linq;
using System.Net;
using System.Text;

namespace SimpleFileServer;

internal sealed record BrowserEntry(string Name, string Path, bool IsDirectory, long? Size, DateTime? ModifiedUtc)
{
    public string Url { get; } = BrowserPage.UrlFor(Path);
    public string? JsonUrl => IsDirectory ? Url + "?format=json" : null;
    public string DownloadUrl => IsDirectory ? Url + "?download=1" : Url;
}

internal static class BrowserPage
{
    public static string UrlFor(string path) => "/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    public static string Render(string path, BrowserEntry[] entries)
    {
        var html = new StringBuilder(Header);
        html.Append("<main><header><nav aria-label=\"Breadcrumbs\"><a href=\"/\">Shared folders</a>");
        string current = "";
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + Uri.EscapeDataString(part);
            html.Append($"<span>/</span><a href=\"{current}\">{WebUtility.HtmlEncode(part)}</a>");
        }

        html.Append($"</nav><div class=\"actions\"><a class=\"button\" href=\"{UrlFor(path)}?format=json\">View JSON</a>");
        if (path.Length > 0)
            html.Append($"<a class=\"button primary\" href=\"{UrlFor(path)}?download=1\">Download ZIP</a>");

        html.Append("""
            </div></header><section><table>
            <thead><tr><th>Name</th><th class="date">Modified (UTC)</th><th class="size">Size</th><th>Download</th></tr></thead>
            <tbody>
            """);
        foreach (var item in entries)
        {
            string name = WebUtility.HtmlEncode(item.Name);
            string icon = item.IsDirectory ? "folder" : "file";
            string action = item.IsDirectory ? "ZIP" : "File";
            html.Append($"""
                <tr><td><a class="name" href="{item.Url}"><svg aria-hidden="true"><use href="#{icon}"/></svg>{name}</a></td>
                <td class="date">{item.ModifiedUtc?.ToString("yyyy-MM-dd HH:mm") ?? "—"}</td>
                <td class="size">{FormatSize(item.Size)}</td>
                <td><a class="download" aria-label="Download {name} ({action})" href="{item.DownloadUrl}"><svg aria-hidden="true"><use href="#download"/></svg>{action}</a></td></tr>
                """);
        }
        if (entries.Length == 0)
            html.Append("<tr><td colspan=\"4\" class=\"empty\">This folder is empty.</td></tr>");

        html.Append("</tbody></table></section>");
        html.Append($"<footer>{entries.Length} {(entries.Length == 1 ? "item" : "items")}</footer></main></body></html>");
        return html.ToString();
    }

    private static string FormatSize(long? size)
    {
        if (size is null) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = size.Value;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }

    private const string Header = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Simple File Server</title>
        <style>
        *{box-sizing:border-box}
        body{margin:0;background:#f5f7fb;color:#17233a;font:15px/1.5 system-ui,sans-serif}
        .bar,main{width:min(1060px,92%);margin:auto}
        .top,section,.button{background:white;border:1px solid #dce2ed}
        .top{border-width:0 0 1px}
        .bar,header,nav,.actions,.name,.download,strong{display:flex;align-items:center;gap:10px}
        .bar,header{justify-content:space-between}
        .bar{height:68px;color:#60708a;font-size:13px}
        strong{font-size:17px;color:#17233a}
        svg{width:22px;height:22px;flex:none;fill:none;stroke:currentColor;stroke-width:1.7;stroke-linejoin:round;stroke-linecap:round}
        strong svg{color:white;background:#315bd9;border-radius:9px;width:36px;height:36px;padding:7px}
        header{margin:36px 0 20px;flex-wrap:wrap;gap:18px}
        nav{flex-wrap:wrap;font-size:21px;font-weight:600;letter-spacing:-.4px;min-width:0}
        nav span{color:#a2aec3;font-weight:400}
        nav a:last-child,.name{color:#17233a}
        a{color:#2853cb;text-decoration:none;overflow-wrap:anywhere}
        a:hover{text-decoration:underline}
        .button{border-radius:8px;padding:8px 14px;font-size:14px;font-weight:600}
        .primary{background:#315bd9;border-color:#315bd9;color:white}
        section{border-radius:13px;overflow:hidden;box-shadow:0 3px 8px #26375c06}
        table{border-collapse:collapse;width:100%;text-align:left;color:#60708a;font-size:14px}
        th,td{padding:15px 20px;white-space:nowrap}
        th{font-size:13px;font-weight:550;background:#fafbfe}
        td{border-top:1px solid #e7ebf2}
        td:first-child{width:100%;white-space:normal}
        tbody tr:hover{background:#f8faff}
        .name{font-size:15px;font-weight:500;gap:13px}
        .name svg{color:#5274ce}
        .size,td:last-child{text-align:right}
        .download{justify-content:end;font-weight:500;gap:5px}
        .download svg{width:17px;height:17px}
        footer{color:#60708a;font-size:13px;margin:15px 0}
        td.empty{text-align:center;padding:50px 0}
        @media(max-width:720px){.date{display:none}td,th{padding:13px 12px}header{margin-top:22px}}
        @media(max-width:480px){.size{display:none}}
        </style></head><body>
        <svg style="display:none" aria-hidden="true">
        <symbol id="folder" viewBox="0 0 24 24"><path fill="#dbe6ff" d="M2 6a2 2 0 0 1 2-2h6l3 3h7a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2z"/></symbol>
        <symbol id="file" viewBox="0 0 24 24"><path d="M5 2h9l5 5v15H5zM14 2v6h5M9 13h6M9 17h4"/></symbol>
        <symbol id="download" viewBox="0 0 24 24"><path d="M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4"/></symbol>
        </svg>
        <div class="top"><div class="bar"><strong><svg viewBox="0 0 24 24" aria-hidden="true">
        <rect x="2" y="3" width="20" height="7" rx="2"/><rect x="2" y="14" width="20" height="7" rx="2"/>
        <path d="M6 6.5h1M6 17.5h1"/></svg>Simple File Server</strong>Read only</div></div>
        """;
}
