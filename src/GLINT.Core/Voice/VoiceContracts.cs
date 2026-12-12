using GLINT.Core.AI;

namespace GLINT.Core.Voice;

/// <summary>Mono PCM audio as floats in [-1, 1].</summary>
public sealed record AudioClip(float[] Samples, int SampleRate)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);

    /// <summary>Peak amplitude; ~0 means the mic delivered silence (muted, or blocked by Windows privacy settings).</summary>
    public float Peak
    {
        get
        {
            var peak = 0f;
            foreach (var s in Samples) peak = Math.Max(peak, Math.Abs(s));
            return peak;
        }
    }
}

public interface IMicrophone
{
    /// <summary>Starts capturing. Throws <see cref="VoiceUnavailableException"/> when no usable device exists.</summary>
    void Start();
    Task<AudioClip> StopAsync(CancellationToken ct = default);
    /// <summary>Loudness 0–1 roughly every 50 ms while recording, raised on a background thread.</summary>
    event EventHandler<float>? LevelChanged;
}

public interface ISpeechToText
{
    /// <summary>Downloads/loads the model ahead of first use.</summary>
    Task WarmUpAsync(CancellationToken ct = default);
    bool IsReady { get; }
    /// <summary>While the model still has to be downloaded: how much is done, 0–1. Null once it's on disk.</summary>
    double? SetupProgress => null;
    Task<string> TranscribeAsync(AudioClip clip, CancellationToken ct = default);
}

public interface ITextToSpeech
{
    /// <summary>Speaks one utterance and completes when playback ends. Cancellation stops playback immediately.</summary>
    Task SpeakAsync(string text, CancellationToken ct = default);

    /// <summary>A hint that this text will be spoken soon, so a voice that takes a moment can start making it now.</summary>
    void Prepare(string text) { }
}

/// <summary>What a talk press is about besides the spoken words.</summary>
/// <param name="Selection">Highlighted text, fetched while the user speaks.</param>
/// <param name="DefaultRequest">What to ask when nothing was said.</param>
public sealed record ListenRequest(Task<string?>? Selection = null, string? DefaultRequest = null);

/// <summary>A captured image and where it was on screen (physical pixels), so the model's pointers can be mapped back.</summary>
public sealed record ScreenShot(ImagePart Image, int Left, int Top, int Width, int Height)
{
    /// <summary>Screen pixel for a model coordinate (Y, X from 0 to 1000 on the image, Gemini's convention).</summary>
    public (int X, int Y) Map(int y, int x) =>
        (Left + (int)Math.Round(Math.Clamp(x, 0, 1000) / 1000.0 * Width), Top + (int)Math.Round(Math.Clamp(y, 0, 1000) / 1000.0 * Height));

    public bool Contains(int x, int y) => x >= Left && x < Left + Width && y >= Top && y < Top + Height;

    /// <summary>The model coordinate (Y, X from 0 to 1000) of a screen pixel; the inverse of <see cref="Map"/>.</summary>
    public (int Y, int X) ToModel(int x, int y) =>
        ((int)Math.Round((y - Top) * 1000.0 / Height), (int)Math.Round((x - Left) * 1000.0 / Width));
}

/// <summary>A spot GLINT points at on screen (physical pixels), in step order.</summary>
public sealed record ScreenPoint(int Step, int X, int Y, string Label);

public interface IScreenCapture
{
    /// <summary>
    /// Captures the monitor the user is working on (the one with the foreground window) as it looks right now
    /// (pixels are grabbed before the first await), or null on failure. GLINT's orb and pointers are never in it.
    /// </summary>
    Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default);
}

public interface IClipboard
{
    /// <summary>Puts text on the clipboard; false when another app has it locked.</summary>
    bool TrySetText(string text);
}

/// <summary>A voice device or engine can't be used. <see cref="Exception.Message"/> is safe to speak or show.</summary>
public sealed class VoiceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
