namespace GLINT.Core.Web;

/// <param name="Text">The useful part of the page itself, when it could be read; otherwise only the snippet is known.</param>
public sealed record WebResult(string Title, string Url, string Snippet, string? Text = null)
{
    /// <summary>"cricbuzz.com" from the URL, for saying where something came from.</summary>
    public string Site => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host : Url;
}

/// <summary>Live weather. Only the place name leaves the PC.</summary>
public interface IWeather
{
    /// <summary>Now and the next days for <paramref name="place"/>, written for the model; says so when the place isn't found
    /// or the service can't be reached.</summary>
    Task<string> ReportAsync(string place, CancellationToken ct = default);
}

/// <summary>Searches the web for current information. Only the search words leave the PC.</summary>
public interface IWebSearch
{
    /// <summary>The best few results, read where possible; empty when the web can't be reached.</summary>
    Task<IReadOnlyList<WebResult>> SearchAsync(string query, CancellationToken ct = default);
}
