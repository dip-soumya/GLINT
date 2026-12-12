using GLINT.Core.Settings;
using GLINT.Core.Voice;
using Microsoft.Extensions.Logging;
using SherpaOnnx;

namespace GLINT.Infrastructure.Windows.Speech;

/// <summary>
/// GLINT's own voice: Kokoro-82M (Apache-2.0; the best-rated open voice in blind tests, Dec 2026) running in-process on
/// the CPU through sherpa-onnx. The model (~350 MB) lives in <c>%USERPROFILE%\.glint\voice</c>. Sentences are made one at
/// a time in the order they're asked for, the next one while the current one plays. Until the model has loaded, when
/// it's missing, when "GLINT's own voice" is off, or if it fails, Windows' voice speaks instead, so GLINT is never silent.
/// </summary>
public sealed partial class KokoroTextToSpeech : ITextToSpeech, IDisposable
{
    private readonly WindowsTextToSpeech _fallback;
    private readonly ISettingsStore _settings;
    private readonly ILogger<KokoroTextToSpeech> _logger;
    private readonly string _modelDirectory;
    private readonly object _gate = new();
    private readonly Dictionary<string, OfflineTts> _engines = []; // by lexicon: US and British voices read words differently
    private readonly Dictionary<(string Voice, string Text), Task<byte[]?>> _made = [];
    /// <summary>The last sentence queued; each new one starts after it, so they come out in order and one at a time.</summary>
    private Task _queue;
    private bool _disposed;

    public KokoroTextToSpeech(WindowsTextToSpeech fallback, ISettingsStore settings, ILogger<KokoroTextToSpeech> logger, string? modelDirectory = null)
    {
        (_fallback, _settings, _logger) = (fallback, settings, logger);
        _modelDirectory = modelDirectory ?? DefaultModelDirectory;
        // Load in the background (a second or two) so the first reply doesn't wait for it.
        _queue = IsInstalled ? Task.Run(() => { Engine(Voice); }) : Task.CompletedTask;
    }

    public static string DefaultModelDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".glint", "voice", "kokoro-multi-lang-v1_0");

    public bool IsInstalled => File.Exists(Path.Combine(_modelDirectory, "model.onnx"));

    private bool Wanted => _settings.Current.GlintVoice && IsInstalled;

    private KokoroVoice Voice => KokoroVoice.Find(_settings.Current.VoiceName);

    public void Prepare(string text)
    {
        if (!Wanted || string.IsNullOrWhiteSpace(text)) return;
        var voice = Voice;
        lock (_gate)
        {
            if (_made.Count > 20) _made.Clear(); // leftovers of interrupted replies
            if (!_made.ContainsKey((voice.Name, text))) _made[(voice.Name, text)] = Enqueue(voice, text);
        }
    }

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        byte[]? wav = null;
        if (Wanted)
        {
            var voice = Voice;
            Task<byte[]?> made;
            lock (_gate)
            {
                if (!_made.Remove((voice.Name, text), out made!)) made = Enqueue(voice, text);
            }
            wav = await made.WaitAsync(ct).ConfigureAwait(false);
        }
        if (wav is null)
        {
            await _fallback.SpeakAsync(text, ct).ConfigureAwait(false);
            return;
        }
        using var stream = new MemoryStream(wav, writable: false);
        await WavPlayer.PlayAsync(stream, ct).ConfigureAwait(false);
    }

    private Task<byte[]?> Enqueue(KokoroVoice voice, string text)
    {
        lock (_gate)
        {
            var made = _queue.ContinueWith(_ => Make(voice, text), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _queue = made;
            return made;
        }
    }

    /// <summary>The sentence as a WAV file in memory; null if the voice can't speak (then Windows' voice does).</summary>
    private byte[]? Make(KokoroVoice voice, string text)
    {
        try
        {
            if (Engine(voice) is not { } engine) return null;
            var audio = engine.Generate(text, _settings.Current.VoiceSpeed, voice.Id);
            try { return Wav.FromSamples(audio.Samples, audio.SampleRate); }
            finally { audio.Dispose(); } // has Dispose but isn't IDisposable
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(_logger, ex);
            return null;
        }
    }

    private OfflineTts? Engine(KokoroVoice voice)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_engines.TryGetValue(voice.Lexicon, out var engine)) return engine;
        }
        var config = new OfflineTtsConfig { MaxNumSentences = 1 };
        config.Model.Kokoro.Model = Path.Combine(_modelDirectory, "model.onnx");
        config.Model.Kokoro.Voices = Path.Combine(_modelDirectory, "voices.bin");
        config.Model.Kokoro.Tokens = Path.Combine(_modelDirectory, "tokens.txt");
        config.Model.Kokoro.DataDir = Path.Combine(_modelDirectory, "espeak-ng-data");
        config.Model.Kokoro.DictDir = Path.Combine(_modelDirectory, "dict");
        config.Model.Kokoro.Lexicon = Path.Combine(_modelDirectory, voice.Lexicon);
        // espeak-ng (used for words not in the lexicon) calls British English "en".
        config.Model.Kokoro.Lang = voice.Lexicon == KokoroVoice.British ? "en" : "en-us";
        // Half the cores: fast enough to stay ahead of playback without making the PC stutter.
        config.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        config.Model.Provider = "cpu";
        var created = new OfflineTts(config);
        lock (_gate)
        {
            if (_disposed || _engines.ContainsKey(voice.Lexicon))
            {
                created.Dispose();
                return _disposed ? null : _engines[voice.Lexicon];
            }
            _engines[voice.Lexicon] = created;
            LogLoaded(_logger, voice.Lexicon);
            return created;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var engine in _engines.Values) engine.Dispose();
            _engines.Clear();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "GLINT's voice loaded ({Lexicon})")]
    private static partial void LogLoaded(ILogger logger, string lexicon);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GLINT's voice failed on a sentence; using the Windows voice")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

/// <summary>Kokoro's English voices that suit GLINT, by name; ids follow kokoro-multi-lang-v1_0's voices.bin.</summary>
public sealed record KokoroVoice(string Name, int Id, string Lexicon)
{
    private const string Us = "lexicon-us-en.txt", Gb = British;
    internal const string British = "lexicon-gb-en.txt";

    public static IReadOnlyList<KokoroVoice> All { get; } =
    [
        new("af_heart", 3, Us), new("af_bella", 2, Us), new("af_nicole", 6, Us), new("af_sarah", 9, Us), new("af_nova", 7, Us),
        new("af_sky", 10, Us), new("af_aoede", 1, Us), new("af_kore", 5, Us), new("bf_emma", 21, Gb), new("bf_isabella", 22, Gb),
        new("bf_alice", 20, Gb), new("bf_lily", 23, Gb), new("hf_alpha", 31, Us), new("hf_beta", 32, Us)
    ];

    /// <summary>The named voice, or the default (af_heart, Kokoro's best-rated) for anything unknown.</summary>
    public static KokoroVoice Find(string? name) => All.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
