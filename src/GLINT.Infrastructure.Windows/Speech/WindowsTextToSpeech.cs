using GLINT.Core.Voice;
using Windows.Media.SpeechSynthesis;

namespace GLINT.Infrastructure.Windows.Speech;

/// <summary>Free, offline speech with the voices built into Windows. Swappable for premium voices later.</summary>
public sealed class WindowsTextToSpeech : ITextToSpeech, IDisposable
{
    private readonly SpeechSynthesizer _synthesizer = new();

    public WindowsTextToSpeech()
    {
        // Prefer a natural-sounding English voice when one is installed; otherwise keep the system default.
        var preferred = SpeechSynthesizer.AllVoices
            .Where(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(v => v.DisplayName.Contains("Natural", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(v => v.Language.Equals("en-IN", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        if (preferred is not null) _synthesizer.Voice = preferred;
        _synthesizer.Options.SpeakingRate = 1.05;
        // Sentences are spoken back to back; the default ~0.7 s of trailing silence made each one feel like a pause.
        _synthesizer.Options.AppendedSilence = SpeechAppendedSilence.Min;
    }

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        SpeechSynthesisStream audio;
        try { audio = await _synthesizer.SynthesizeTextToStreamAsync(text).AsTask(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new VoiceUnavailableException("Windows speech isn't working on this PC.", ex);
        }

        using (audio) await WavPlayer.PlayAsync(audio.AsStreamForRead(), ct).ConfigureAwait(false);
    }

    public void Dispose() => _synthesizer.Dispose();
}
