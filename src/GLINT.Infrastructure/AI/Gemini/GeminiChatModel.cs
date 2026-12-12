using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GLINT.Core.AI;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure.AI.Gemini;

/// <summary>
/// Gemini adapter over the REST API with Server-Sent-Events streaming. No SDK dependency: the surface we
/// need is small, and owning it gives precise control of timeouts, retries and error mapping.
/// </summary>
public sealed partial class GeminiChatModel(HttpClient http, ISecretStore secrets, ILogger<GeminiChatModel> logger) : IChatModel
{
    public static readonly Uri BaseAddress = new("https://generativelanguage.googleapis.com/v1beta/");
    public const string ApiKeyEnvironmentVariable = "GEMINI_API_KEY";
    internal static TimeSpan HeaderTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);
    internal static TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);
    private const int MaxRetries = 2;

    public string ProviderName => "Google Gemini";

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ValidateModelName(request.Model);
        var body = JsonSerializer.SerializeToUtf8Bytes(ToWire(request), GeminiJson.Default.GeminiRequest);
        var key = await GetApiKeyAsync(cancellationToken).ConfigureAwait(false);

        // One linked CTS doubles as header timeout, then as a per-chunk idle watchdog.
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var response = await SendWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Post, $"models/{model}:streamGenerateContent?alt=sse")
            {
                Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } }
            }, key, watchdog, cancellationToken).ConfigureAwait(false);

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(watchdog.Token).ConfigureAwait(false), Encoding.UTF8);
        var finished = false;
        while (true)
        {
            watchdog.CancelAfter(IdleTimeout);
            string? line;
            try { line = await reader.ReadLineAsync(watchdog.Token).ConfigureAwait(false); }
            catch (Exception ex) when (Classify(ex, cancellationToken) is { } mapped) { throw mapped; }
            if (line is null)
            {
                // A stream that ends without a finish reason was cut off; a partial reply mustn't pass as complete.
                if (!finished) throw new AiProviderException(AiErrorKind.Network, "Gemini's reply was cut off.");
                yield break;
            }
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var chunk = ParseEvent(line.AsSpan(5).Trim());
            if (chunk is null) continue;
            finished |= chunk.FinishReason is not null;
            yield return chunk;
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        var key = await GetApiKeyAsync(cancellationToken).ConfigureAwait(false);
        var names = new List<string>();
        string? page = null;
        do
        {
            using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var uri = "models?pageSize=1000" + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            using var response = await SendWithRetryAsync(() => new HttpRequestMessage(HttpMethod.Get, uri), key, watchdog, cancellationToken).ConfigureAwait(false);
            GModelList? list;
            try
            {
                await using var s = await response.Content.ReadAsStreamAsync(watchdog.Token).ConfigureAwait(false);
                list = await JsonSerializer.DeserializeAsync(s, GeminiJson.Default.GModelList, watchdog.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (Classify(ex, cancellationToken) is { } mapped) { throw mapped; }
            foreach (var m in list?.Models ?? [])
                if (m.SupportedGenerationMethods?.Contains("generateContent") == true)
                    names.Add(m.Name.StartsWith("models/", StringComparison.Ordinal) ? m.Name[7..] : m.Name);
            page = list?.NextPageToken is { Length: > 0 } next ? next : null;
        } while (page is not null);
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private async Task<string> GetApiKeyAsync(CancellationToken ct)
    {
        var key = await secrets.GetAsync(SecretNames.GeminiApiKey, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key)) key = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable);
        return string.IsNullOrWhiteSpace(key)
            ? throw new AiProviderException(AiErrorKind.MissingApiKey, "No Gemini API key configured.")
            : key.Trim();
    }

    /// <summary>Retries 429/5xx only before any bytes are streamed, so a retry can never duplicate output.</summary>
    private async Task<HttpResponseMessage> SendWithRetryAsync(Func<HttpRequestMessage> factory, string key, CancellationTokenSource watchdog, CancellationToken userToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            watchdog.CancelAfter(HeaderTimeout);
            HttpResponseMessage response;
            using (var request = factory())
            {
                request.Headers.Add("x-goog-api-key", key);
                try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, watchdog.Token).ConfigureAwait(false); }
                catch (Exception ex) when (Classify(ex, userToken) is { } mapped) { throw mapped; }
            }
            if (response.IsSuccessStatusCode) return response;

            using (response)
            {
                AiProviderException error;
                try { error = await ReadErrorAsync(response, watchdog.Token).ConfigureAwait(false); }
                catch (Exception ex) when (Classify(ex, userToken) is { } mapped) { throw mapped; }
                if (attempt < MaxRetries && error.IsTransient)
                {
                    watchdog.CancelAfter(Timeout.InfiniteTimeSpan); // pause the header timer during backoff
                    var delay = response.Headers.RetryAfter?.Delta is { } ra && ra < TimeSpan.FromSeconds(10) ? ra : RetryBaseDelay * (1 << attempt);
                    LogRetry(logger, (int)response.StatusCode, attempt + 1, delay.TotalMilliseconds);
                    await Task.Delay(delay, userToken).ConfigureAwait(false);
                    continue;
                }
                LogFailure(logger, (int)response.StatusCode, error.Kind);
                throw error;
            }
        }
    }

    private static async Task<AiProviderException> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? message = null, status = null;
        try
        {
            var payload = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var env = JsonSerializer.Deserialize(payload, GeminiJson.Default.GErrorEnvelope);
            (message, status) = (env?.Error?.Message, env?.Error?.Status);
        }
        catch (JsonException) { /* Non-JSON error body (e.g. proxy HTML): fall back to the status code alone. */ }
        message ??= response.ReasonPhrase ?? "Request failed.";
        return new AiProviderException(MapStatus(response.StatusCode, status, message), message);
    }

    internal static AiErrorKind MapStatus(HttpStatusCode code, string? status, string message) => code switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiErrorKind.Authentication,
        HttpStatusCode.BadRequest when message.Contains("API key", StringComparison.OrdinalIgnoreCase) => AiErrorKind.Authentication,
        HttpStatusCode.TooManyRequests => AiErrorKind.RateLimited,
        >= HttpStatusCode.InternalServerError => AiErrorKind.Unavailable,
        _ when status == "RESOURCE_EXHAUSTED" => AiErrorKind.RateLimited,
        >= HttpStatusCode.BadRequest => AiErrorKind.InvalidRequest,
        _ => AiErrorKind.Unknown
    };

    /// <summary>Maps transport failures; returns null for user cancellation so it propagates untouched.</summary>
    private static AiProviderException? Classify(Exception ex, CancellationToken userToken) => ex switch
    {
        AiProviderException => null,
        OperationCanceledException when userToken.IsCancellationRequested => null,
        OperationCanceledException => new AiProviderException(AiErrorKind.Timeout, "Gemini did not respond in time.", ex),
        HttpRequestException or IOException => new AiProviderException(AiErrorKind.Network, ex.Message, ex),
        JsonException => new AiProviderException(AiErrorKind.Unknown, "Malformed response from Gemini.", ex),
        _ => null
    };

    internal static ChatStreamChunk? ParseEvent(ReadOnlySpan<char> json)
    {
        if (json.IsEmpty) return null;
        GResponse? r;
        try { r = JsonSerializer.Deserialize(json, GeminiJson.Default.GResponse); }
        catch (JsonException ex) { throw new AiProviderException(AiErrorKind.Unknown, "Malformed stream event from Gemini.", ex); }
        if (r is null) return null;
        // Errors can also arrive mid-stream (after a 200); swallowing them would look like a reply that just stops.
        if (r.Error is { } error)
            throw new AiProviderException(MapStatus((HttpStatusCode)error.Code, error.Status, error.Message ?? ""), error.Message ?? "Gemini stream error.");
        if (r.PromptFeedback?.BlockReason is { } block)
            throw new AiProviderException(AiErrorKind.ContentBlocked, $"Prompt blocked: {block}");

        var candidate = r.Candidates is { Count: > 0 } c ? c[0] : null;
        string? text = null;
        if (candidate?.Content?.Parts is { } parts)
        {
            foreach (var p in parts)
                if (p.Thought != true && !string.IsNullOrEmpty(p.Text)) text = text is null ? p.Text : text + p.Text;
        }
        var finish = candidate?.FinishReason switch
        {
            null or "" or "FINISH_REASON_UNSPECIFIED" => (FinishReason?)null,
            "STOP" => FinishReason.Stop,
            "MAX_TOKENS" => FinishReason.MaxTokens,
            "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION" => FinishReason.Safety,
            _ => FinishReason.Other
        };
        var usage = r.UsageMetadata is { } u && finish is not null ? new TokenUsage(u.PromptTokenCount, u.CandidatesTokenCount) : null;
        return text is null && finish is null ? null : new ChatStreamChunk(text, finish, usage);
    }

    internal static GeminiRequest ToWire(ChatRequest request)
    {
        var contents = new List<GContent>(request.Messages.Count);
        foreach (var m in request.Messages)
        {
            var parts = new List<GPart>(m.Parts.Count);
            foreach (var p in m.Parts)
                parts.Add(p switch
                {
                    TextPart t => new GPart(Text: t.Text),
                    ImagePart i => new GPart(InlineData: new GInlineData(i.MimeType, Convert.ToBase64String(i.Data.Span))),
                    _ => throw new NotSupportedException($"Content part {p.GetType().Name} is not supported by Gemini.")
                });
            contents.Add(new GContent(m.Role == ChatRole.User ? "user" : "model", parts));
        }
        var system = string.IsNullOrWhiteSpace(request.SystemInstruction) ? null : new GContent(null, [new GPart(Text: request.SystemInstruction)]);
        var config = request.Options is { } o
            ? new GGenerationConfig(o.Temperature, o.MaxOutputTokens, o.JsonOutput ? "application/json" : null)
            : null;
        return new GeminiRequest(contents, system, config);
    }

    /// <summary>Model names go into the URL path, so only a strict character set is accepted.</summary>
    internal static string ValidateModelName(string model)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Length > 100)
            throw new AiProviderException(AiErrorKind.InvalidRequest, "Invalid model name.");
        foreach (var ch in model)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.' or '_'))
                throw new AiProviderException(AiErrorKind.InvalidRequest, $"Invalid model name '{model}'.");
        return model;
    }

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All
    })
    { BaseAddress = BaseAddress, Timeout = Timeout.InfiniteTimeSpan };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gemini returned {StatusCode}; retry {Attempt} in {DelayMs} ms")]
    private static partial void LogRetry(ILogger logger, int statusCode, int attempt, double delayMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gemini request failed with {StatusCode} ({Kind})")]
    private static partial void LogFailure(ILogger logger, int statusCode, AiErrorKind kind);
}
