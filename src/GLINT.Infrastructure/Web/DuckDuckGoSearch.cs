using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using GLINT.Core.Web;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure.Web;

/// <summary>
/// Free web search with no account or key: DuckDuckGo's HTML results page, then the top pages are read so the model gets
/// the facts, not just the snippets. Gemini's own Google Search isn't available on free API keys (Dec 2026).
/// Queries and pages are never logged.
/// </summary>
public sealed partial class DuckDuckGoSearch(HttpClient http, ILogger<DuckDuckGoSearch> logger) : IWebSearch
{
    internal const int MaxResults = 5;
    internal const int PagesRead = 3;
    internal const int MaxPageChars = 1_800;
    private const int MaxDownload = 1_500_000;
    private static readonly TimeSpan PageLimit = TimeSpan.FromSeconds(4);

    public static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) GLINT/1.0");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-IN,en;q=0.9");
        return client;
    }

    public async Task<IReadOnlyList<WebResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        try
        {
            var page = await http.GetStringAsync(new Uri("https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query.Trim())), ct);
            var results = ParseResults(page);
            var words = Words(query);
            // Read the top pages at the same time; a slow or blocked page just keeps its snippet.
            var read = await Task.WhenAll(results.Take(PagesRead).Select(r => ReadAsync(r, words, ct)));
            var pagesRead = read.Count(r => r.Text is not null);
            LogSearched(logger, results.Count, pagesRead);
            return [.. read, .. results.Skip(PagesRead)];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            LogFailed(logger, ex);
            return [];
        }
    }

    private async Task<WebResult> ReadAsync(WebResult result, string[] words, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(PageLimit);
        try
        {
            using var response = await http.GetAsync(new Uri(result.Url), HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is not ("text/html" or "text/plain")) return result;
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[MaxDownload];
            var total = 0;
            int n;
            while (total < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(total), limit.Token)) > 0) total += n;
            var text = Relevant(PageText(Encoding.UTF8.GetString(buffer, 0, total)), words);
            return text.Length < 80 ? result : result with { Text = text };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or UriFormatException or IOException && !ct.IsCancellationRequested)
        {
            return result;
        }
    }

    /// <summary>Results from DuckDuckGo's HTML page, ads skipped, links unwrapped from its redirect.</summary>
    internal static List<WebResult> ParseResults(string html)
    {
        var results = new List<WebResult>();
        foreach (Match m in Result().Matches(html))
        {
            if (m.Groups["class"].Value.Contains("result--ad", StringComparison.Ordinal)) continue;
            var url = Unwrap(WebUtility.HtmlDecode(m.Groups["href"].Value));
            if (url is null || results.Any(r => r.Url == url)) continue;
            results.Add(new WebResult(Clean(m.Groups["title"].Value), url, Clean(m.Groups["snippet"].Value)));
            if (results.Count == MaxResults) break;
        }
        return results;
    }

    /// <summary>"//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.cricbuzz.com%2F&amp;rut=…" → "https://www.cricbuzz.com/".</summary>
    private static string? Unwrap(string href)
    {
        var url = href.StartsWith("//", StringComparison.Ordinal) ? "https:" + href : href;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        if (u.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase))
        {
            var target = u.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("uddg=", StringComparison.Ordinal));
            if (target is null) return null;
            url = Uri.UnescapeDataString(target[5..]);
        }
        return Uri.TryCreate(url, UriKind.Absolute, out var final) && final.Scheme is "http" or "https" ? final.ToString() : null;
    }

    /// <summary>A page's readable text: no scripts, styles, menus or markup.</summary>
    internal static string PageText(string html)
    {
        var body = NoiseBlocks().Replace(html, " ");
        body = Breaks().Replace(body, "\n");
        body = Tags().Replace(body, " ");
        body = WebUtility.HtmlDecode(body);
        return string.Join('\n', body.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length >= 25));
    }

    /// <summary>The lines that mention the search words most, in page order, up to a budget.</summary>
    internal static string Relevant(string text, string[] words)
    {
        var lines = text.Split('\n');
        var picked = lines.Select((l, i) => (Line: l, Index: i, Score: words.Count(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenBy(x => x.Index).ToList();
        var sb = new StringBuilder();
        foreach (var (line, _, _) in (picked.Count > 0 ? picked : lines.Select((l, i) => (l, i, 0)).ToList()).OrderBy(x => x.Item2))
        {
            if (sb.Length + line.Length > MaxPageChars) break;
            sb.Append(line).Append('\n');
        }
        return sb.ToString().Trim();
    }

    private static string[] Words(string query) =>
        [.. query.Split((char[])[' ', ',', '?', '.', '!', '"'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2)];

    private static string Clean(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, "")), " ").Trim();

    [GeneratedRegex(@"<div class=""(?<class>[^""]*\bresult\b[^""]*)"".*?<a[^>]*class=""result__a""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>.*?class=""result__snippet""[^>]*>(?<snippet>.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex Result();

    [GeneratedRegex(@"<(script|style|noscript|svg|nav|header|footer|form|iframe|template)\b.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NoiseBlocks();

    [GeneratedRegex(@"<(br|/p|/div|/li|/h[1-6]|/tr|/section|/article)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [LoggerMessage(Level = LogLevel.Information, Message = "Web search: {Results} results, {Read} pages read")]
    private static partial void LogSearched(ILogger logger, int results, int read);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Web search failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
