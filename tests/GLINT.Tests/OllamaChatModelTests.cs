using System.Net;
using System.Text;
using GLINT.Core.AI;
using GLINT.Infrastructure.AI.Ollama;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class OllamaChatModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (OllamaChatModel, ScriptedHandler) Create(params Func<HttpRequestMessage, HttpResponseMessage>[] script)
    {
        var handler = new ScriptedHandler(script);
        return (new OllamaChatModel(new HttpClient(handler) { BaseAddress = OllamaChatModel.BaseAddress }, NullLogger<OllamaChatModel>.Instance), handler);
    }

    private static Func<HttpRequestMessage, HttpResponseMessage> Ndjson(params string[] lines) => _ => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Join('\n', lines) + "\n", Encoding.UTF8, "application/x-ndjson")
    };

    private static readonly ChatRequest Request = new("gemma3:4b", "be nice",
        [new ChatMessage(ChatRole.User, [new ImagePart(new byte[] { 1, 2, 3 }, "image/jpeg"), new TextPart("what's this?")])],
        new GenerationOptions(Temperature: 0.5));

    [Fact]
    public async Task Streams_ndjson_and_sends_system_images_and_options()
    {
        var (model, handler) = Create(Ndjson(
            """{"message":{"role":"assistant","content":"Hel"},"done":false}""",
            """{"message":{"role":"assistant","content":"lo"},"done":false}""",
            """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop","prompt_eval_count":12,"eval_count":2}"""));

        var chunks = await model.StreamAsync(Request, Ct).ToListAsync(Ct);

        Assert.Equal("Hello", string.Concat(chunks.Select(c => c.TextDelta)));
        Assert.Equal(FinishReason.Stop, chunks[^1].FinishReason);
        Assert.Equal(new TokenUsage(12, 2), chunks[^1].Usage);
        var body = handler.Requests.Single().Body!;
        Assert.Contains("\"role\":\"system\",\"content\":\"be nice\"", body, StringComparison.Ordinal);
        Assert.Contains("\"images\":[\"AQID\"]", body, StringComparison.Ordinal);
        Assert.Contains("\"temperature\":0.5", body, StringComparison.Ordinal);
        Assert.Contains("\"stream\":true", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_model_tells_the_user_how_to_install_it()
    {
        var (model, _) = Create(ScriptedHandler.Status(HttpStatusCode.NotFound, """{"error":"model 'gemma3:4b' not found"}"""));
        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
        Assert.Equal(AiErrorKind.InvalidRequest, ex.Kind);
        Assert.Contains("ollama pull gemma3:4b", ex.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Not_running_is_a_network_error_with_a_helpful_message()
    {
        var (model, _) = Create(_ => throw new HttpRequestException("refused"));
        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
        Assert.Equal(AiErrorKind.Network, ex.Kind);
        Assert.Contains("Ollama", ex.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Error_mid_stream_is_surfaced()
    {
        var (model, _) = Create(Ndjson("""{"message":{"content":"a"},"done":false}""", """{"error":"out of memory"}"""));
        await Assert.ThrowsAsync<AiProviderException>(async () => await model.StreamAsync(Request, Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Lists_installed_models()
    {
        var (model, _) = Create(ScriptedHandler.Status(HttpStatusCode.OK, """{"models":[{"name":"qwen3:8b"},{"name":"gemma3:4b"}]}"""));
        Assert.Equal(["gemma3:4b", "qwen3:8b"], await model.ListModelsAsync(Ct));
    }
}
