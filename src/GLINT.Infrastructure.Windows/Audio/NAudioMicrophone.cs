using GLINT.Core.Voice;
using NAudio.Wave;

namespace GLINT.Infrastructure.Windows.Audio;

/// <summary>
/// Default-device capture at 16 kHz mono (what Whisper wants), buffered in memory for one utterance.
/// Start/Stop are called from one thread; only the sample buffer is shared with the capture thread.
/// Device calls are never made while holding that buffer's lock (Stop/Dispose may wait for the capture thread).
/// </summary>
public sealed class NAudioMicrophone : IMicrophone, IDisposable
{
    public const int SampleRate = 16_000;
    /// <summary>Hard cap so a stuck key can't record forever (~4 MB).</summary>
    private const long MaxBytes = SampleRate * 2L * 120;

    private WaveIn? _device;
    private MemoryStream _pcm = new();
    private Task _stopped = Task.CompletedTask;

    public void Start()
    {
        Release();
        if (WaveIn.DeviceCount == 0) throw new VoiceUnavailableException("I can't find a microphone. Plug one in and try again.");
        var pcm = _pcm = new MemoryStream();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new WaveIn { WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 50 };
        device.DataAvailable += (_, e) =>
        {
            lock (pcm)
                if (pcm.Length < MaxBytes) pcm.Write(e.Buffer, 0, e.BytesRecorded);
            LevelChanged?.Invoke(this, Level(e.Buffer.AsSpan(0, e.BytesRecorded)));
        };
        device.RecordingStopped += (_, _) => stopped.TrySetResult();
        try { device.StartRecording(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            device.Dispose();
            throw new VoiceUnavailableException("I couldn't open the microphone. Check that Windows lets desktop apps use it.", ex);
        }
        (_device, _stopped) = (device, stopped.Task);
    }

    public async Task<AudioClip> StopAsync(CancellationToken ct = default)
    {
        if (_device is not { } device) return new AudioClip([], SampleRate);
        var pcm = _pcm;
        device.StopRecording();
        try { await _stopped.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
        catch (TimeoutException) { /* use what arrived */ }
        finally { if (_device == device) Release(); }

        lock (pcm)
        {
            var bytes = pcm.GetBuffer().AsSpan(0, (int)pcm.Length);
            var samples = new float[bytes.Length / 2];
            for (var i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(bytes.Slice(i * 2, 2)) / 32768f;
            return new AudioClip(samples, SampleRate);
        }
    }

    public event EventHandler<float>? LevelChanged;

    /// <summary>RMS of 16-bit samples, scaled so normal speech lands around 0.3–0.8.</summary>
    private static float Level(ReadOnlySpan<byte> pcm16)
    {
        if (pcm16.Length < 2) return 0;
        double sum = 0;
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
        {
            var s = BitConverter.ToInt16(pcm16.Slice(i, 2)) / 32768.0;
            sum += s * s;
        }
        return (float)Math.Min(1, Math.Sqrt(sum / (pcm16.Length / 2)) * 8);
    }

    private void Release()
    {
        _device?.Dispose();
        _device = null;
    }

    public void Dispose()
    {
        Release();
        _pcm.Dispose();
    }
}
