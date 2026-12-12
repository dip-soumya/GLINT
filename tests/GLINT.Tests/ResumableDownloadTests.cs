using System.Net;
using System.Net.Http.Headers;
using GLINT.Infrastructure.Net;

namespace GLINT.Tests;

public sealed class ResumableDownloadTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Uri Source = new("https://example.test/model.bin");
    private readonly TempDir _dir = new();
    private readonly byte[] _data = Enumerable.Range(0, 1000).Select(i => (byte)(i * 7)).ToArray();

    private string Target => Path.Combine(_dir.Path, "model.bin");
    private string Partial => Target + ".part";

    public void Dispose() => _dir.Dispose();

    private ResumableDownload Download(ScriptedHandler handler, int attempts = 3) =>
        new(new HttpClient(handler), Source, Target, _data.Length)
        {
            RetryDelay = TimeSpan.Zero, StallTimeout = TimeSpan.FromMilliseconds(200), Attempts = attempts
        };

    /// <summary>The server's answer to a request starting at <paramref name="from"/> (honouring Range).</summary>
    private HttpResponseMessage Serve(HttpRequestMessage request, Stream? body = null)
    {
        var from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
        var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new StreamContent(body ?? new MemoryStream(_data[from..]))
        };
        if (from > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, _data.Length - 1, _data.Length);
        else response.Content.Headers.ContentLength = _data.Length;
        return response;
    }

    [Fact]
    public async Task Picks_up_where_an_earlier_download_stopped()
    {
        await File.WriteAllBytesAsync(Partial, _data[..400], Ct);
        var handler = new ScriptedHandler(r => Serve(r));
        var download = Download(handler);
        Assert.Equal(0.4, download.Progress, 3);

        await download.RunAsync(Ct);

        Assert.Equal(400, handler.Requests[0].Request.Headers.Range!.Ranges.First().From);
        Assert.Equal(_data, await File.ReadAllBytesAsync(Target, Ct));
        Assert.False(File.Exists(Partial));
        Assert.Equal(1, download.Progress, 3);
    }

    [Fact]
    public async Task Starts_over_when_the_server_ignores_the_resume_point()
    {
        await File.WriteAllBytesAsync(Partial, new byte[400], Ct);
        var handler = new ScriptedHandler(_ => Serve(new HttpRequestMessage())); // full file, 200
        await Download(handler).RunAsync(Ct);
        Assert.Equal(_data, await File.ReadAllBytesAsync(Target, Ct));
    }

    [Fact]
    public async Task A_dropped_connection_is_retried_from_where_it_dropped()
    {
        var handler = new ScriptedHandler(r => Serve(r, new BreaksAfter(_data, 300)), r => Serve(r));
        await Download(handler).RunAsync(Ct);

        Assert.Equal(300, handler.Requests[1].Request.Headers.Range!.Ranges.First().From);
        Assert.Equal(_data, await File.ReadAllBytesAsync(Target, Ct));
    }

    [Fact]
    public async Task A_stalled_download_is_retried()
    {
        var handler = new ScriptedHandler(r => Serve(r, new BreaksAfter(_data, 300, hang: true)), r => Serve(r));
        await Download(handler).RunAsync(Ct);
        Assert.Equal(_data, await File.ReadAllBytesAsync(Target, Ct));
    }

    [Fact]
    public async Task Gives_up_after_the_last_attempt_and_keeps_what_it_has()
    {
        var handler = new ScriptedHandler(r => Serve(r, new BreaksAfter(_data, 300)), r => Serve(r, new BreaksAfter(_data[300..], 200)));
        await Assert.ThrowsAnyAsync<IOException>(() => Download(handler, attempts: 2).RunAsync(Ct));
        Assert.False(File.Exists(Target));
        Assert.Equal(500, new FileInfo(Partial).Length);
    }

    /// <summary>Serves some bytes, then either fails like a dropped connection or stops sending (a stall).</summary>
    private sealed class BreaksAfter(byte[] data, int limit, bool hang = false) : Stream
    {
        private int _position;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_position >= limit)
            {
                if (!hang) throw new IOException("Connection reset.");
                await Task.Delay(Timeout.Infinite, ct);
            }
            var n = Math.Min(buffer.Length, Math.Min(limit, data.Length) - _position);
            data.AsMemory(_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
