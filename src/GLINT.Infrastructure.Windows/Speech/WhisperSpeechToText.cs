using System.Text;
using System.Text.RegularExpressions;
using GLINT.Core.Voice;
using GLINT.Infrastructure.Net;
using Microsoft.Extensions.Logging;
using Whisper.net;

namespace GLINT.Infrastructure.Windows.Speech;

/// <summary>
/// Local, free speech recognition with whisper.cpp (via Whisper.net). The model (~148 MB) is downloaded once
/// into the GLINT data folder, resuming if a download was cut off; audio never leaves the PC.
/// </summary>
public sealed partial class WhisperSpeechToText : ISpeechToText, IDisposable
{
    private const string ModelFile = "ggml-base.en.bin";
    private const long ModelBytes = 147_964_211;
    private static readonly Uri ModelUrl = new("https://huggingface.co/sandrohanea/whisper.net/resolve/v3/classic/ggml-base.en.bin");
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string _path;
    private readonly ResumableDownload _download;
    private readonly ILogger<WhisperSpeechToText> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _lock = new();
    private Task<WhisperFactory>? _loading;

    public WhisperSpeechToText(string modelDirectory, ILogger<WhisperSpeechToText> logger)
    {
        _path = Path.Combine(modelDirectory, ModelFile);
        _download = new ResumableDownload(Http, ModelUrl, _path, ModelBytes);
        _logger = logger;
    }

    public bool IsReady => _loading is { IsCompletedSuccessfully: true };

    public double? SetupProgress => IsReady || File.Exists(_path) ? null : _download.Progress;

    /// <summary>Starts (or joins) loading the model; cancelling only stops this caller's wait, not the download.</summary>
    public Task WarmUpAsync(CancellationToken ct = default) => LoadAsync().WaitAsync(ct);

    public async Task<string> TranscribeAsync(AudioClip clip, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        var factory = await LoadAsync().WaitAsync(ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // whisper.cpp runs synchronously inside the native call; keep it off the caller's (UI) thread.
            return await Task.Run(async () =>
            {
                await using var processor = factory.CreateBuilder().WithLanguage("en").WithNoContext().Build();
                var text = new StringBuilder();
                await foreach (var segment in processor.ProcessAsync(clip.Samples, ct).ConfigureAwait(false))
                    text.Append(segment.Text);
                return Clean(text.ToString());
            }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>One load at a time, shared by every caller; a failed one is retried on the next call.</summary>
    private Task<WhisperFactory> LoadAsync()
    {
        lock (_lock)
        {
            if (_loading is null || _loading.IsFaulted || _loading.IsCanceled)
                _loading = Task.Run(() => LoadCoreAsync(_shutdown.Token));
            return _loading;
        }
    }

    private async Task<WhisperFactory> LoadCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
        {
            LogDownloading(_logger, ModelFile, _download.Progress);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            try { await _download.RunAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException)
            {
                throw new VoiceUnavailableException(
                    "I couldn't finish downloading my hearing. Check your internet connection; I'll pick up where I left off.", ex);
            }
        }
        try { return WhisperFactory.FromPath(_path); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            throw new VoiceUnavailableException("My speech recognition engine failed to start. Installing the latest Microsoft Visual C++ Redistributable usually fixes this.", ex);
        }
    }

    /// <summary>Whisper emits markers like [BLANK_AUDIO] or (music) for non-speech; those aren't words.</summary>
    internal static string Clean(string text) => Whitespace().Replace(NonSpeech().Replace(text, " "), " ").Trim();

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*")]
    private static partial Regex NonSpeech();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading speech model {File} (resuming at {Progress:P0})")]
    private static partial void LogDownloading(ILogger logger, string file, double progress);

    public void Dispose()
    {
        _shutdown.Cancel();
        if (_loading is { IsCompletedSuccessfully: true } loaded) loaded.Result.Dispose();
        _shutdown.Dispose();
        _gate.Dispose();
    }
}
