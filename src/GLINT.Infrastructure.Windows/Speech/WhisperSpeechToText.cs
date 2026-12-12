using System.Text;
using System.Text.RegularExpressions;
using GLINT.Core.Voice;
using Microsoft.Extensions.Logging;
using Whisper.net;
using Whisper.net.Ggml;

namespace GLINT.Infrastructure.Windows.Speech;

/// <summary>
/// Local, free speech recognition with whisper.cpp (via Whisper.net). The model (~150 MB) is downloaded once
/// from Hugging Face into the GLINT data folder; audio never leaves the PC.
/// </summary>
public sealed partial class WhisperSpeechToText(string modelDirectory, ILogger<WhisperSpeechToText> logger) : ISpeechToText, IDisposable
{
    private const GgmlType ModelType = GgmlType.BaseEn;
    private const string ModelFile = "ggml-base.en.bin";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;

    public bool IsReady => _factory is not null;

    public async Task WarmUpAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { await EnsureLoadedAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<string> TranscribeAsync(AudioClip clip, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var factory = await EnsureLoadedAsync(ct).ConfigureAwait(false);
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

    private async Task<WhisperFactory> EnsureLoadedAsync(CancellationToken ct)
    {
        if (_factory is not null) return _factory;
        var path = Path.Combine(modelDirectory, ModelFile);
        if (!File.Exists(path))
        {
            LogDownloading(logger, ModelFile);
            Directory.CreateDirectory(modelDirectory);
            var partial = path + ".part";
            try
            {
                await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(ModelType, QuantizationType.NoQuantization, ct).ConfigureAwait(false))
                await using (var target = File.Create(partial))
                    await source.CopyToAsync(target, ct).ConfigureAwait(false);
                File.Move(partial, path, overwrite: true); // only a complete download ever gets the real name
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                File.Delete(partial);
                throw new VoiceUnavailableException("I couldn't download my speech model. Check your internet connection and try again.", ex);
            }
        }
        try { return _factory = WhisperFactory.FromPath(path); }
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading speech model {File}")]
    private static partial void LogDownloading(ILogger logger, string file);

    public void Dispose()
    {
        _factory?.Dispose();
        _gate.Dispose();
    }
}
