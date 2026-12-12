using System.Net;
using System.Text.Json;
using GLINT.Core.AI;
using GLINT.Core.Settings;
using GLINT.Infrastructure.AI.Gemini;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class GeminiChatModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChatRequest Request = new("gemini-test", "be nice", [ChatMessage.FromText(ChatRole.User, "hi")], new(0.5));

    static GeminiChatModelTests() => GeminiChatModel.RetryBaseDelay = TimeSpan.FromMilliseconds(1);

    private static async Task<(GeminiChatModel Model, ScriptedHandler Handler)> CreateAsync(params Func<HttpRequestMessage, HttpResponseMessage>[] script)
    {
        var handler = new ScriptedHandler(script);
        var secrets = new MemorySecretStore();
        await secrets.SetAsync(SecretNames.GeminiApiKey, "test-key", Ct);
        var http = new HttpClient(handler) { BaseAddress = GeminiChatModel.BaseAddress };
        return (new GeminiChatModel(http, secrets, NullLogger<GeminiChatModel>.Instance), handler);
    }

    private const string Hello = """{"candidates":[{"content":{"role":"model","parts":[{"text":"Hel"}]}}]}""";
    private const string World = """{"candidates":[{"content":{"role":"model","parts":[{"text":"lo"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":2}}""";

    [Fact]
    public async Task Streams_sse_events_and_sends_correct_request()
    {
        var (model, handler) = await CreateAsync(ScriptedHandler.Sse(Hello, World));

        var chunks = await model.StreamAsync(Request, Ct).ToListAsync(Ct);

        Assert.Equal("Hello", string.Concat(chunks.Select(c => c.TextDelta)));
        Assert.Equal(FinishReason.Stop, chunks[^1].FinishReason);
        Assert.Equal(new TokenUsage(5, 2), chunks[^1].Usage);

        var (req, body) = handler.Requests.Single();
        Assert.Equal("/v1beta/models/gemini-test:streamGenerateContent", req.RequestUri!.AbsolutePath);
        Assert.Equal("test-key", req.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("test-key", req.RequestUri.ToString(), StringComparison.Ordinal); // key never in URL/logs
        using var doc = JsonDocument.Parse(body!);
        Assert.Equal("user", doc.RootElement.GetProperty("contents")[0].GetProperty("role").GetString());
        Assert.Equal("be nice", doc.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal(0.5, doc.RootElement.GetProperty("generationConfig").GetProperty("temperature").GetDouble());
    }

    [Fact]
    public async Task Errors_mid_stream_and_cut_off_streams_are_not_passed_off_as_complete_replies()
    {
        // Seen live on the free tier under load: a 200 stream that turns into an error event.
        var (busy, _) = await CreateAsync(ScriptedHandler.Sse(Hello,
            """{"error":{"code":503,"message":"This model is currently experiencing high demand.","status":"UNAVAILABLE"}}"""));
        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await busy.StreamAsync(Request, Ct).ToListAsync(Ct));
        Assert.Equal(AiErrorKind.Unavailable, ex.Kind);

        var (cut, _) = await CreateAsync(ScriptedHandler.Sse(Hello)); // no finish reason, then the connection ends
        Assert.Equal(AiErrorKind.Network, (await Assert.ThrowsAsync<AiProviderException>(async () => await cut.StreamAsync(Request, Ct).ToListAsync(Ct))).Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", AiErrorKind.Authentication)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT"}}""", AiErrorKind.Authentication)]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":404,"message":"models/x is not found","status":"NOT_FOUND"}}""", AiErrorKind.InvalidRequest)]
    [InlineData(HttpStatusCode.TooManyRequests, "", AiErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html>proxy</html>", AiErrorKind.Unavailable)]
    public async Task Http_errors_are_mapped(HttpStatusCode code, string body, AiErrorKind expected)
    {
        var (model, _) = await CreateAsync(ScriptedHandler.Status(code, body));
        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
        Assert.Equal(expected, ex.Kind);
    }

    [Fact]
    public async Task Transient_errors_are_retried_before_streaming()
    {
        var (model, handler) = await CreateAsync(ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable), ScriptedHandler.Sse(World));
        var chunks = await model.StreamAsync(Request, Ct).ToListAsync(Ct);
        Assert.Equal("lo", chunks.Single().TextDelta);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Retries_are_bounded()
    {
        var (model, handler) = await CreateAsync(ScriptedHandler.Status(HttpStatusCode.TooManyRequests));
        await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Missing_api_key_fails_without_network_call()
    {
        var handler = new ScriptedHandler(ScriptedHandler.Sse(World));
        var model = new GeminiChatModel(new HttpClient(handler) { BaseAddress = GeminiChatModel.BaseAddress }, new MemorySecretStore(), NullLogger<GeminiChatModel>.Instance);
        if (Environment.GetEnvironmentVariable(GeminiChatModel.ApiKeyEnvironmentVariable) is { Length: > 0 }) return; // dev machine fallback active

        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
        Assert.Equal(AiErrorKind.MissingApiKey, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Stalled_stream_times_out()
    {
        var old = GeminiChatModel.IdleTimeout;
        GeminiChatModel.IdleTimeout = TimeSpan.FromMilliseconds(100);
        try
        {
            var (model, _) = await CreateAsync(ScriptedHandler.Stream(new StalledStream()));
            var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
            Assert.Equal(AiErrorKind.Timeout, ex.Kind);
        }
        finally { GeminiChatModel.IdleTimeout = old; }
    }

    [Fact]
    public async Task User_cancellation_is_not_reported_as_timeout()
    {
        var (model, _) = await CreateAsync(ScriptedHandler.Stream(new StalledStream()));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await model.StreamAsync(Request, cts.Token).ToListAsync(cts.Token));
    }

    [Fact]
    public async Task Lists_only_generate_content_models()
    {
        const string list = """{"models":[{"name":"models/gemini-b","supportedGenerationMethods":["generateContent"]},{"name":"models/embed","supportedGenerationMethods":["embedContent"]},{"name":"models/gemini-a","supportedGenerationMethods":["countTokens","generateContent"]}]}""";
        var (model, _) = await CreateAsync(ScriptedHandler.Status(HttpStatusCode.OK, list));
        Assert.Equal(["gemini-a", "gemini-b"], await model.ListModelsAsync(Ct));
    }

    [Fact]
    public void Blocked_prompt_throws_content_blocked()
    {
        var ex = Assert.Throws<AiProviderException>(() => GeminiChatModel.ParseEvent("""{"promptFeedback":{"blockReason":"SAFETY"}}"""));
        Assert.Equal(AiErrorKind.ContentBlocked, ex.Kind);
    }

    [Fact]
    public void Thought_parts_are_excluded()
    {
        var chunk = GeminiChatModel.ParseEvent("""{"candidates":[{"content":{"parts":[{"text":"thinking…","thought":true},{"text":"answer"}]}}]}""");
        Assert.Equal("answer", chunk!.TextDelta);
    }

    [Theory]
    [InlineData("gemini-2.5-flash", true)]
    [InlineData("gemini-flash-latest", true)]
    [InlineData("../../evil", false)]
    [InlineData("model?key=x", false)]
    [InlineData("", false)]
    public void Model_names_are_validated(string name, bool valid)
    {
        if (valid) Assert.Equal(name, GeminiChatModel.ValidateModelName(name));
        else Assert.Throws<AiProviderException>(() => GeminiChatModel.ValidateModelName(name));
    }

    [Fact]
    public void Images_are_sent_as_inline_base64()
    {
        var req = new ChatRequest("m", null, [new ChatMessage(ChatRole.User, [new ImagePart(new byte[] { 1, 2, 3 }, "image/png")])]);
        var part = GeminiChatModel.ToWire(req).Contents[0].Parts[0];
        Assert.Equal(("image/png", "AQID"), (part.InlineData!.MimeType, part.InlineData.Data));
    }
}
