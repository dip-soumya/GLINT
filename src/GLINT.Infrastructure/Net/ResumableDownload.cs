using System.Net;

namespace GLINT.Infrastructure.Net;

/// <summary>
/// Downloads a large file into "&lt;target&gt;.part", picking up where an earlier attempt stopped, retrying when the
/// connection drops or stalls, and giving the file its real name only once it's complete.
/// </summary>
public sealed class ResumableDownload(HttpClient http, Uri source, string target, long expectedBytes)
{
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);
    internal int Attempts { get; init; } = 5;
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    private long _have = -1;
    private long _total;

    private string Partial => target + ".part";

    /// <summary>How much is on disk, 0–1 (counts a partial file left by an earlier run).</summary>
    public double Progress
    {
        get
        {
            var have = Interlocked.Read(ref _have);
            if (have < 0) have = File.Exists(Partial) ? new FileInfo(Partial).Length : 0;
            var total = Interlocked.Read(ref _total) is > 0 and var t ? t : expectedBytes;
            return Math.Clamp((double)have / total, 0, 1);
        }
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await AttemptAsync(ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < Attempts && !ct.IsCancellationRequested
                && ex is HttpRequestException or IOException or TimeoutException)
            {
                await Task.Delay(RetryDelay * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task AttemptAsync(CancellationToken ct)
    {
        var have = File.Exists(Partial) ? new FileInfo(Partial).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);
        using var response = await Stalls(() => http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token), ct)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            File.Delete(Partial); // the partial file doesn't match the server's any more; start over
            throw new IOException("The server rejected the resume point.");
        }
        response.EnsureSuccessStatusCode();

        var resumed = response.StatusCode == HttpStatusCode.PartialContent;
        if (!resumed) have = 0;
        var total = response.Content.Headers.ContentRange?.Length
            ?? (response.Content.Headers.ContentLength is { } length ? have + length : expectedBytes);
        Interlocked.Exchange(ref _total, total);
        Interlocked.Exchange(ref _have, have);

        var body = await Stalls(() => response.Content.ReadAsStreamAsync(stall.Token), ct).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            var file = new FileStream(Partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, useAsync: true);
            await using (file.ConfigureAwait(false))
            {
                var buffer = new byte[1 << 16];
                while (true)
                {
                    stall.CancelAfter(StallTimeout); // a stall is no bytes for this long, not a slow download
                    var read = await Stalls(() => body.ReadAsync(buffer, stall.Token).AsTask(), ct).ConfigureAwait(false);
                    if (read == 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    Interlocked.Add(ref _have, read);
                }
            }
        }

        var got = new FileInfo(Partial).Length;
        if (got != total) throw new IOException($"The download stopped at {got} of {total} bytes.");
        File.Move(Partial, target, overwrite: true);
    }

    /// <summary>Turns the stall timer firing into a retryable TimeoutException; the caller cancelling stays a cancel.</summary>
    private static async Task<T> Stalls<T>(Func<Task<T>> step, CancellationToken ct)
    {
        try { return await step().ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The download stalled.");
        }
    }
}
