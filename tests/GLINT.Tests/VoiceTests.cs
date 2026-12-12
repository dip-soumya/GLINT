using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class SentenceChunkerTests
{
    [Fact]
    public void Splits_on_sentence_ends_followed_by_space_but_not_decimals()
    {
        var c = new SentenceChunker();
        Assert.Empty(c.Append("Version 3.5 is"));
        Assert.Equal(["Version 3.5 is out."], c.Append(" out. It's"));
        Assert.Equal(["It's fast!"], c.Append(" fast! Want"));
        Assert.Empty(c.Append(" more?"));
        Assert.Equal("Want more?", c.Flush());
        Assert.Null(c.Flush());
    }

    [Fact]
    public void Line_breaks_end_a_chunk_and_markdown_is_not_read_aloud()
    {
        var c = new SentenceChunker();
        Assert.Equal(["Steps", "Open the settings", "Click Save"], c.Append("## Steps\n- **Open** the `settings`\n1. Click [Save](http://x)\n"));
    }
}

public sealed class HotkeyTests
{
    [Theory]
    [InlineData("ctrl + alt + g", "Ctrl+Alt+G", 0x47u)]
    [InlineData("Win+Shift+Space", "Shift+Win+Space", 0x20u)]
    [InlineData("alt+ctrl+f9", "Ctrl+Alt+F9", 0x78u)]
    [InlineData("Ctrl+Alt+7", "Ctrl+Alt+7", 0x37u)]
    public void Parses_and_normalises(string text, string expected, uint virtualKey)
    {
        Assert.True(Hotkey.TryParse(text, out var key));
        Assert.Equal(expected, key.ToString());
        Assert.Equal(virtualKey, key.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("G")]            // no modifier: would hijack normal typing
    [InlineData("Ctrl+Alt")]     // no key
    [InlineData("Ctrl+A+B")]     // two keys
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+Tab")]
    public void Rejects_invalid(string text) => Assert.False(Hotkey.TryParse(text, out _));

    [Fact]
    public void Settings_repair_a_bad_hotkey_to_the_default()
        => Assert.Equal(Hotkey.Default, new GlintSettings { TalkHotkey = "nonsense" }.Normalize().TalkHotkey);
}

public sealed class ModelRouterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeChatModel _cloud = new();
    private readonly FakeChatModel _local = new() { Handler = (_, _) => FakeChatModel.Chunks("local") };

    private ModelRouter Router(string? localModel = "gemma3:4b")
        => new(_cloud, _local, new FakeSettingsStore(new() { LocalModel = localModel }), NullLogger<ModelRouter>.Instance);

    private static ChatRequest Request(string model) => new(model, null, [ChatMessage.FromText(ChatRole.User, "hi")]);

    private static async IAsyncEnumerable<ChatStreamChunk> Fail(AiErrorKind kind)
    {
        await Task.Yield();
        throw new AiProviderException(kind, "boom");
#pragma warning disable CS0162 // makes this an iterator
        yield break;
#pragma warning restore CS0162
    }

    private static async Task<string> TextAsync(IAsyncEnumerable<ChatStreamChunk> s) => string.Concat(await s.Select(c => c.TextDelta).ToListAsync());

    [Fact]
    public async Task Local_prefix_goes_straight_to_the_local_model()
    {
        Assert.Equal("local", await TextAsync(Router().StreamAsync(Request("local:qwen"), Ct)));
        Assert.Equal("qwen", _local.LastRequest!.Model);
        Assert.Null(_cloud.LastRequest);
    }

    [Fact]
    public async Task A_busy_cloud_model_hands_over_to_the_backup_models_before_local()
    {
        var asked = new List<string>();
        _cloud.Handler = (r, _) =>
        {
            asked.Add(r.Model);
            return r.Model == GlintSettings.BackupModels[^1] ? FakeChatModel.Chunks("backup") : Fail(AiErrorKind.Unavailable);
        };
        Assert.Equal("backup", await TextAsync(Router().StreamAsync(Request("gemini"), Ct)));
        Assert.Equal(["gemini", .. GlintSettings.BackupModels], asked);
        Assert.Null(_local.LastRequest);

        asked.Clear();
        _cloud.Handler = (r, _) => { asked.Add(r.Model); return Fail(AiErrorKind.Network); }; // offline: backups won't help
        Assert.Equal("local", await TextAsync(Router().StreamAsync(Request("gemini"), Ct)));
        Assert.Equal(["gemini"], asked);
    }

    [Theory]
    [InlineData(AiErrorKind.RateLimited)]
    [InlineData(AiErrorKind.Network)]
    [InlineData(AiErrorKind.MissingApiKey)]
    public async Task Falls_back_to_local_when_the_cloud_fails_before_any_output(AiErrorKind kind)
    {
        _cloud.Handler = (_, _) => Fail(kind);
        Assert.Equal("local", await TextAsync(Router().StreamAsync(Request("gemini"), Ct)));
        Assert.Equal("gemma3:4b", _local.LastRequest!.Model);
    }

    [Fact]
    public async Task No_fallback_without_a_local_model_or_for_non_transient_errors()
    {
        _cloud.Handler = (_, _) => Fail(AiErrorKind.RateLimited);
        await Assert.ThrowsAsync<AiProviderException>(() => TextAsync(Router(localModel: null).StreamAsync(Request("gemini"), Ct)));
        _cloud.Handler = (_, _) => Fail(AiErrorKind.Authentication);
        await Assert.ThrowsAsync<AiProviderException>(() => TextAsync(Router().StreamAsync(Request("gemini"), Ct)));
        Assert.Null(_local.LastRequest);
    }

    [Fact]
    public async Task Mid_stream_failure_is_not_retried_locally()
    {
        _cloud.Handler = (_, _) => FakeChatModel.FailAfter("partial", AiErrorKind.Network);
        await Assert.ThrowsAsync<AiProviderException>(() => TextAsync(Router().StreamAsync(Request("gemini"), Ct)));
        Assert.Null(_local.LastRequest);
    }

    [Fact]
    public async Task Lists_cloud_and_prefixed_local_models()
    {
        _local.Models = ["gemma3:4b"];
        Assert.Equal(["gemini-a", "gemini-b", "local:gemma3:4b"], await Router().ListModelsAsync(Ct));
    }
}

public sealed class VoiceAssistantTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new() { Handler = (_, _) => FakeChatModel.Chunks("Sure. Your build", " failed on line 3.", " Fix the typo.") };
    private readonly AssistantActivity _activity = new();
    private readonly FakeMicrophone _mic = new();
    private readonly FakeSpeechToText _stt = new();
    private readonly FakeSpeech _tts = new();
    private readonly FakeScreen _screen = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly IConversationStore _store;
    private readonly FakeSettingsStore _settingsStore = new();
    private readonly VoiceAssistant _sut;

    public VoiceAssistantTests()
    {
        _store = Db.Store(_dir);
        var conversations = new ConversationService(_model, _store, _settingsStore, _activity, NoMemory.Instance, TimeProvider.System, NullLogger<ConversationService>.Instance);
        _sut = new VoiceAssistant(conversations, _mic, _stt, _tts, _screen, _clipboard, _settingsStore, _activity, TimeProvider.System, NullLogger<VoiceAssistant>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Question_is_transcribed_answered_with_the_screen_and_spoken_sentence_by_sentence()
    {
        Guid? updated = null;
        _sut.ConversationUpdated += (_, id) => updated = id;

        _sut.BeginListening();
        Assert.Equal(AssistantState.Listening, _activity.State);
        await _sut.EndListeningAsync();

        Assert.Equal(["Sure.", "Your build failed on line 3.", "Fix the typo."], _tts.Spoken);
        Assert.Equal(AssistantState.Completed, _activity.State);
        var parts = _model.LastRequest!.Messages[^1].Parts;
        Assert.IsType<ImagePart>(parts[0]);
        Assert.Equal("why did my build fail", Assert.IsType<TextPart>(parts[1]).Text);
        Assert.Contains("read aloud", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);
        Assert.DoesNotContain("is off in GLINT's Settings", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);

        var stored = await _store.GetMessagesAsync(updated!.Value, 10, Ct);
        Assert.Equal(["why did my build fail", "Sure. Your build failed on line 3. Fix the typo."], stored.Select(m => m.Text));
    }

    [Fact]
    public async Task While_the_hearing_model_downloads_GLINT_says_how_far_along_instead_of_waiting_then_says_when_ready()
    {
        _stt.Progress = 0.427;
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(["Still setting up my hearing: 42% done. I'll tell you when I'm ready."], _tts.Spoken);
        Assert.Equal(0, _stt.Transcribed);
        Assert.Null(_model.LastRequest);
        Assert.Equal(AssistantState.Completed, _activity.State);

        _stt.Progress = null;
        _stt.Setup.SetResult();
        await SpokenAsync(2);
        Assert.Equal("All set, I can hear you now. Hold the key and talk to me.", _tts.Spoken[1]);
    }

    [Fact]
    public async Task A_failed_hearing_download_is_said_out_loud()
    {
        _stt.Progress = 0.1;
        _sut.BeginListening();
        await _sut.EndListeningAsync();
        _stt.Setup.SetException(new VoiceUnavailableException("I couldn't finish downloading my hearing."));
        await SpokenAsync(2);
        Assert.Equal("I couldn't finish downloading my hearing.", _tts.Spoken[1]);
    }

    [Theory]
    [InlineData(0, "for the first time")]
    [InlineData(0.004, "for the first time")]
    [InlineData(0.999, "99% done")]
    public void Setup_line_says_first_time_or_how_far_along(double progress, string expected) =>
        Assert.Contains(expected, VoiceAssistant.SetupLine(progress), StringComparison.Ordinal);

    private async Task SpokenAsync(int count)
    {
        for (var i = 0; i < 250 && _tts.Spoken.Count < count; i++) await Task.Delay(20, Ct);
        Assert.Equal(count, _tts.Spoken.Count);
    }

    [Fact]
    public async Task Follow_up_questions_continue_the_same_conversation()
    {
        var ids = new List<Guid>();
        _sut.ConversationUpdated += (_, id) => ids.Add(id);
        for (var i = 0; i < 2; i++)
        {
            _sut.BeginListening();
            await _sut.EndListeningAsync();
        }
        Assert.Equal(2, ids.Count);
        Assert.Equal(ids[0], ids[1]);
    }

    [Fact]
    public async Task Silence_is_reported_out_loud_and_nothing_is_sent()
    {
        _mic.Clip = new AudioClip(new float[16_000], 16_000);
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Contains("can't hear", Assert.Single(_tts.Spoken), StringComparison.Ordinal);
        Assert.Null(_model.LastRequest);
    }

    [Fact]
    public async Task Empty_transcript_without_the_screen_and_too_short_clips_are_ignored()
    {
        await _settingsStore.SaveAsync(_settingsStore.Current with { VoiceSeesScreen = false }, Ct);
        _stt.Text = "  ";
        _sut.BeginListening();
        await _sut.EndListeningAsync();
        _mic.Clip = new AudioClip([0.5f, 0.5f], 16_000);
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Empty(_tts.Spoken);
        Assert.Null(_model.LastRequest);
        Assert.Equal(AssistantState.Idle, _activity.State);
    }

    [Fact]
    public async Task Without_screen_sight_glint_says_its_switched_off_instead_of_asking_for_a_screenshot()
    {
        await _settingsStore.SaveAsync(_settingsStore.Current with { VoiceSeesScreen = false }, Ct);
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.IsType<TextPart>(Assert.Single(_model.LastRequest!.Messages[^1].Parts));
        Assert.Contains("is off in GLINT's Settings", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Talking_again_interrupts_the_reply_and_starts_listening()
    {
        _model.Handler = (_, ct) => FakeChatModel.Hang("First sentence. ", ct);
        _sut.BeginListening();
        var answering = _sut.EndListeningAsync();
        await _tts.FirstSpoken.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        _sut.BeginListening(); // barge-in
        await answering.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.True(_sut.IsListening);
        Assert.Equal(AssistantState.Listening, _activity.State);
    }

    [Fact]
    public async Task Selected_text_is_sent_with_the_spoken_request()
    {
        _stt.Text = "translate this to Hindi";
        _sut.BeginListening(new ListenRequest(Selection: Task.FromResult<string?>("  Good morning  ")));
        await _sut.EndListeningAsync();

        var text = Assert.IsType<TextPart>(_model.LastRequest!.Messages[^1].Parts[^1]).Text;
        Assert.StartsWith("translate this to Hindi", text, StringComparison.Ordinal);
        Assert.Contains("\"\"\"\nGood morning\n\"\"\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Selected_text_with_nothing_said_means_explain_it()
    {
        _mic.Clip = new AudioClip(new float[16_000], 16_000); // silence
        _sut.BeginListening(new ListenRequest(Selection: Task.FromResult<string?>("O(n log n)")));
        await _sut.EndListeningAsync();

        var text = Assert.IsType<TextPart>(_model.LastRequest!.Messages[^1].Parts[^1]).Text;
        Assert.StartsWith(VoiceAssistant.DefaultSelectionRequest, text, StringComparison.Ordinal);
        Assert.NotEmpty(_tts.Spoken);
    }

    [Fact]
    public async Task A_drafted_message_is_copied_and_spoken_without_the_marker()
    {
        _model.Handler = (_, _) => FakeChatModel.Chunks("Here you go:\n> happy bday riya!! ", "have the best day 🏎️\nIt's copied.");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal("happy bday riya!! have the best day 🏎️", _clipboard.Text);
        Assert.Equal(["Here you go:", "happy bday riya!!", "have the best day 🏎️", "It's copied."], _tts.Spoken);
        Assert.DoesNotContain(_tts.Spoken, s => s.Contains('>', StringComparison.Ordinal));
    }

    [Fact]
    public async Task Style_samples_from_the_users_own_messages_reach_the_prompt()
    {
        var c = await _store.CreateAsync("old", Ct);
        await _store.AppendMessageAsync(c.Id, ChatRole.User, "bro lock in fr 💀", MessageStatus.Complete, Ct);
        _sut.BeginListening();
        await _sut.EndListeningAsync();
        Assert.Contains("- bro lock in fr 💀", _model.LastRequest!.SystemInstruction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pointers_in_the_reply_are_mapped_to_the_screen_and_not_spoken()
    {
        var pointed = new List<IReadOnlyList<ScreenPoint>>();
        _sut.PointRequested += (_, p) => pointed.Add(p);
        _model.Handler = (_, _) => FakeChatModel.Chunks("Click Save [[point:", "100,950:Save]]. Then Export", " [[point:500,500:Export]].");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(2, pointed.Count); // raised as each pointer completed
        Assert.Equal([new ScreenPoint(1, 1050, 130, "Save"), new ScreenPoint(2, 600, 450, "Export")], pointed[^1]);
        Assert.Equal(["Click Save.", "Then Export."], _tts.Spoken);
    }

    [Fact]
    public async Task Saying_nothing_means_explain_the_screen()
    {
        _stt.Text = ""; // held the key, said nothing
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        var parts = _model.LastRequest!.Messages[^1].Parts;
        Assert.IsType<ImagePart>(parts[0]);
        Assert.Equal(VoiceAssistant.DefaultScreenRequest, Assert.IsType<TextPart>(parts[1]).Text);
        Assert.Contains("[[point:Y,X", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);

        await _settingsStore.SaveAsync(_settingsStore.Current with { VoiceSeesScreen = false }, Ct);
        _sut.BeginListening(); // screen sight off: no capture, and saying nothing means nothing
        await _sut.EndListeningAsync();
        Assert.Equal(1, _screen.Captures);
        Assert.Equal(AssistantState.Idle, _activity.State);
    }

    [Fact]
    public async Task Provider_errors_are_spoken()
    {
        _model.Handler = (_, _) => FakeChatModel.FailAfter("", AiErrorKind.Authentication);
        _sut.BeginListening();
        await _sut.EndListeningAsync();
        Assert.Contains("API key", Assert.Single(_tts.Spoken), StringComparison.Ordinal);
        Assert.Equal(AssistantState.Error, _activity.State);
    }

    private sealed class FakeMicrophone : IMicrophone
    {
        public AudioClip Clip { get; set; } = new([.. Enumerable.Repeat(0.2f, 16_000)], 16_000);
        public void Start() { }
        public Task<AudioClip> StopAsync(CancellationToken ct = default) => Task.FromResult(Clip);
        public event EventHandler<float>? LevelChanged { add { } remove { } }
    }

    private sealed class FakeSpeechToText : ISpeechToText
    {
        public string Text { get; set; } = "why did my build fail";
        /// <summary>Set to pretend the model is still downloading; finish with <see cref="Setup"/>.</summary>
        public double? Progress { get; set; }
        public TaskCompletionSource Setup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Transcribed { get; private set; }
        public bool IsReady => Progress is null;
        public double? SetupProgress => Progress;
        public Task WarmUpAsync(CancellationToken ct = default) => Progress is null ? Task.CompletedTask : Setup.Task.WaitAsync(ct);
        public Task<string> TranscribeAsync(AudioClip clip, CancellationToken ct = default)
        {
            Transcribed++;
            return Task.FromResult(Text);
        }
    }

    private sealed class FakeSpeech : ITextToSpeech
    {
        public List<string> Spoken { get; } = [];
        public TaskCompletionSource FirstSpoken { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task SpeakAsync(string text, CancellationToken ct = default)
        {
            lock (Spoken) Spoken.Add(text);
            FirstSpoken.TrySetResult();
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
        }
    }

    private sealed class FakeClipboard : IClipboard
    {
        public string? Text { get; private set; }
        public bool TrySetText(string text) { Text = text; return true; }
    }

    private sealed class FakeScreen : IScreenCapture
    {
        public int Captures { get; private set; }
        public Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default)
        {
            Captures++;
            return Task.FromResult<ScreenShot?>(new ScreenShot(new ImagePart(new byte[] { 1, 2, 3 }, "image/jpeg"), 100, 50, 1000, 800));
        }
    }
}
