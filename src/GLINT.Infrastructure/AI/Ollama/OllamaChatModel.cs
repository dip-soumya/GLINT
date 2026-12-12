using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GLINT.Core.AI;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure.AI.Ollama;

/// <summary>
/// Local models through Ollama (https://ollama.com) over its REST API on localhost. Free, offline, private:
/// nothing leaves the PC. Streams newline-delimited JSON.
/// </summary>
public sealed partial class OllamaChatModel(HttpClient http, ILogger<OllamaChatModel> logger) : IChatModel
{
    public static readonly Uri BaseAddress = new("http://localhost:11434/");
    // Generous: the first request after start-up loads the model weights into memory.
    internal static TimeSpan HeaderTimeout { get; set; } = TimeSpan.FromMinutes(2);
    internal static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(2);

    private const string NotRunning = "Your local model isn't available. Make sure Ollama is installed and running.";

    public string ProviderName => "Ollama (local)";

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = JsonSerializer.SerializeToUtf8Bytes(ToWire(request), OllamaJson.Default.OllamaChatRequest);

        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(HeaderTimeout);
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } }
        };
        HttpResponseMessage response;
        try { response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, watchdog.Token).ConfigureAwait(false); }
        catch (Exception ex) when (Classify(ex, cancellationToken) is { } mapped) { throw mapped; }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                AiProviderException error;
                try { error = await ReadErrorAsync(response, request.Model, watchdog.Token).ConfigureAwait(false); }
                catch (Exception ex) when (Classify(ex, cancellationToken) is { } mapped) { throw mapped; }
                LogFailure(logger, (int)response.StatusCode, error.Kind);
                throw error;
            }

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(watchdog.Token).ConfigureAwait(false), Encoding.UTF8);
            while (true)
            {
                watchdog.CancelAfter(IdleTimeout);
                string? line;
                try { line = await reader.ReadLineAsync(watchdog.Token).ConfigureAwait(false); }
                catch (Exception ex) when (Classify(ex, cancellationToken) is { } mapped) { throw mapped; }
                if (line is null) yield break;

                var chunk = ParseLine(line);
                if (chunk is not null) yield return chunk;
                if (chunk?.FinishReason is not null) yield break;
            }
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await http.GetAsync(new Uri("api/tags", UriKind.Relative), watchdog.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new AiProviderException(AiErrorKind.Unavailable, $"Ollama returned {(int)response.StatusCode}.", userMessage: NotRunning);
            await using var s = await response.Content.ReadAsStreamAsync(watchdog.Token).ConfigureAwait(false);
            var tags = await JsonSerializer.DeserializeAsync(s, OllamaJson.Default.OTags, watchdog.Token).ConfigureAwait(false);
            return [.. (tags?.Models ?? []).Select(m => m.Name).Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (Classify(ex, cancellationToken) is { } mapped) { throw mapped; }
    }

    private static async Task<AiProviderException> ReadErrorAsync(HttpResponseMessage response, string model, CancellationToken ct)
    {
        string? message = null;
        try { message = JsonSerializer.Deserialize(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), OllamaJson.Default.OError)?.Error; }
        catch (JsonException) { /* plain-text body: status code is enough */ }
        message ??= response.ReasonPhrase ?? "Request failed.";
        return response.StatusCode == HttpStatusCode.NotFound
            ? new AiProviderException(AiErrorKind.InvalidRequest, message,
                userMessage: $"The local model \"{model}\" isn't installed. Run: ollama pull {model}")
            : new AiProviderException(response.StatusCode >= HttpStatusCode.InternalServerError ? AiErrorKind.Unavailable : AiErrorKind.InvalidRequest, message);
    }

    /// <summary>Maps transport failures; returns null for user cancellation so it propagates untouched.</summary>
    private static AiProviderException? Classify(Exception ex, CancellationToken userToken) => ex switch
    {
        AiProviderException => null,
        OperationCanceledException when userToken.IsCancellationRequested => null,
        OperationCanceledException => new AiProviderException(AiErrorKind.Timeout, "Ollama did not respond in time.", ex),
        HttpRequestException or IOException => new AiProviderException(AiErrorKind.Network, ex.Message, ex, NotRunning),
        JsonException => new AiProviderException(AiErrorKind.Unknown, "Malformed response from Ollama.", ex),
        _ => null
    };

    internal static ChatStreamChunk? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        OChatChunk? c;
        try { c = JsonSerializer.Deserialize(line, OllamaJson.Default.OChatChunk); }
        catch (JsonException ex) { throw new AiProviderException(AiErrorKind.Unknown, "Malformed stream event from Ollama.", ex); }
        if (c is null) return null;
        if (c.Error is { } error) throw new AiProviderException(AiErrorKind.Unavailable, error);

        var text = string.IsNullOrEmpty(c.Message?.Content) ? null : c.Message.Content;
        if (!c.Done) return text is null ? null : new ChatStreamChunk(text);
        var finish = c.DoneReason == "length" ? FinishReason.MaxTokens : FinishReason.Stop;
        return new ChatStreamChunk(text, finish, new TokenUsage(c.PromptEvalCount, c.EvalCount));
    }

    internal static OllamaChatRequest ToWire(ChatRequest request)
    {
        var messages = new List<OMessage>(request.Messages.Count + 1);
        if (!string.IsNullOrWhiteSpace(request.SystemInstruction)) messages.Add(new OMessage("system", request.SystemInstruction));
        foreach (var m in request.Messages)
        {
            var text = new StringBuilder();
            List<string>? images = null;
            foreach (var p in m.Parts)
            {
                switch (p)
                {
                    case TextPart t: text.Append(t.Text); break;
                    case ImagePart i: (images ??= []).Add(Convert.ToBase64String(i.Data.Span)); break;
                    default: throw new NotSupportedException($"Content part {p.GetType().Name} is not supported by Ollama.");
                }
            }
            messages.Add(new OMessage(m.Role == ChatRole.User ? "user" : "assistant", text.ToString(), images));
        }
        var options = request.Options is { } o ? new OOptions(o.Temperature, o.MaxOutputTokens) : null;
        return new OllamaChatRequest(request.Model, messages, Stream: true, options, request.Options?.JsonOutput == true ? "json" : null);
    }

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    { BaseAddress = BaseAddress, Timeout = Timeout.InfiniteTimeSpan };

    [LoggerMessage(Level = LogLevel.Error, Message = "Ollama request failed with {StatusCode} ({Kind})")]
    private static partial void LogFailure(ILogger logger, int statusCode, AiErrorKind kind);
}
