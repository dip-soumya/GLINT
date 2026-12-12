using GLINT.Core.Voice;
using NAudio.Wave;

namespace GLINT.Infrastructure.Windows.Speech;

internal static class Wav
{
    /// <summary>16-bit mono WAV bytes for float samples in [-1, 1].</summary>
    public static byte[] FromSamples(float[] samples, int sampleRate)
    {
        using var stream = new MemoryStream(44 + samples.Length * 2);
        using (var writer = new WaveFileWriter(stream, new WaveFormat(sampleRate, 16, 1)))
        {
            foreach (var s in samples) writer.WriteSample(Math.Clamp(s, -1f, 1f));
        }
        return stream.ToArray();
    }
}

/// <summary>Plays a WAV stream to the default output and completes when it ends. Cancellation stops it immediately.</summary>
internal static class WavPlayer
{
    public static async Task PlayAsync(Stream wav, CancellationToken ct)
    {
        using var reader = new WaveFileReader(wav);
        using var output = new WaveOut { BufferMilliseconds = 50 }; // small buffers: ~60 ms start/stop overhead instead of ~400 ms
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, _) => finished.TrySetResult();
        try
        {
            output.Init(reader);
            output.Play();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new VoiceUnavailableException("I couldn't play sound. Check your speakers or headphones.", ex);
        }
        using (ct.Register(output.Stop))
            await finished.Task.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }
}
