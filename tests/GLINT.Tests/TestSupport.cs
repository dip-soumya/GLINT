using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using GLINT.Core.AI;
using GLINT.Core.Settings;
using GLINT.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace GLINT.Tests;

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("glint-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}

internal sealed class FakeChatModel : IChatModel
{
    public Func<ChatRequest, CancellationToken, IAsyncEnumerable<ChatStreamChunk>> Handler { get; set; } = (_, _) => Chunks("Hello", " there");
    public ChatRequest? LastRequest { get; private set; }
    public IReadOnlyList<string> Models { get; set; } = ["gemini-a", "gemini-b"];
    public string ProviderName => "Fake";

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        return Handler(request, cancellationToken);
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Models);

    public static async IAsyncEnumerable<ChatStreamChunk> Chunks(params string[] parts)
    {
        foreach (var p in parts) { await Task.Yield(); yield return new ChatStreamChunk(p); }
        yield return new ChatStreamChunk(null, FinishReason.Stop);
    }

    /// <summary>Yields one chunk, then blocks until cancelled.</summary>
    public static async IAsyncEnumerable<ChatStreamChunk> Hang(string first, [EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return new ChatStreamChunk(first);
        await Task.Delay(Timeout.Infinite, ct);
    }

    public static async IAsyncEnumerable<ChatStreamChunk> FailAfter(string first, AiErrorKind kind)
    {
        await Task.Yield();
        yield return new ChatStreamChunk(first);
        throw new AiProviderException(kind, "boom");
    }
}

internal sealed class FakeSettingsStore(GlintSettings? initial = null) : ISettingsStore
{
    public GlintSettings Current { get; private set; } = initial ?? new GlintSettings();
    public event EventHandler<GlintSettings>? Changed;
    public Task SaveAsync(GlintSettings settings, CancellationToken ct = default)
    {
        Current = settings.Normalize();
        Changed?.Invoke(this, Current);
        return Task.CompletedTask;
    }
}

internal sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values = [];
    public Task<string?> GetAsync(string name, CancellationToken ct = default) => Task.FromResult(_values.GetValueOrDefault(name));
    public Task SetAsync(string name, string value, CancellationToken ct = default) { _values[name] = value; return Task.CompletedTask; }
    public Task DeleteAsync(string name, CancellationToken ct = default) { _values.Remove(name); return Task.CompletedTask; }
}

/// <summary>Scripted HTTP responses, consumed in order. Records requests for assertions.</summary>
internal sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses) : HttpMessageHandler
{
    private int _next;
    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
        return responses[Math.Min(_next++, responses.Length - 1)](request);
    }

    public static Func<HttpRequestMessage, HttpResponseMessage> Sse(params string[] jsonEvents) => _ => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(jsonEvents.Select(e => $"data: {e}\r\n\r\n")), Encoding.UTF8, "text/event-stream")
    };

    public static Func<HttpRequestMessage, HttpResponseMessage> Status(HttpStatusCode code, string body = "") => _ => new(code)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    public static Func<HttpRequestMessage, HttpResponseMessage> Stream(Stream s) => _ => new(HttpStatusCode.OK) { Content = new StreamContent(s) };
}

/// <summary>A response stream that never produces data until disposed — simulates a stalled connection.</summary>
internal sealed class StalledStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return 0;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class NoMemory : GLINT.Core.Memory.IPersonalMemory
{
    public static NoMemory Instance { get; } = new();
    public Task<string?> BuildContextAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult<string?>(null);
    public void Learn(string userText, string? model = null) { }
}

internal static class Db
{
    public static SqliteConversationStore Store(TempDir dir, TimeProvider? time = null)
        => new(new SqliteDatabase(dir.File("glint.db")), time ?? TimeProvider.System);
}
