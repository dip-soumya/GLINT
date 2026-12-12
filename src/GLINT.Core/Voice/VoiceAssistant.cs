using System.Text;
using System.Threading.Channels;
using GLINT.Core.Agent;
using GLINT.Core.Personality;
using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Voice;

/// <summary>
/// Push-to-talk loop: record → transcribe → ask (with a screenshot) → speak the reply sentence by sentence while it
/// streams → if the reply hands over a task ([[do:…]]), carry it out on the PC. Pressing talk again interrupts whatever
/// GLINT is doing (barge-in); during a task it only stops the task.
/// Call from one thread at a time (the UI thread).
/// </summary>
public sealed partial class VoiceAssistant(
    ConversationService conversations,
    IMicrophone microphone,
    ISpeechToText speechToText,
    ITextToSpeech textToSpeech,
    IScreenCapture screen,
    IClipboard clipboard,
    ISettingsStore settings,
    IAssistantActivity activity,
    TimeProvider time,
    ILogger<VoiceAssistant> logger,
    ComputerAgent? agent = null,
    Opener? opener = null)
{
    internal static readonly TimeSpan MinClip = TimeSpan.FromMilliseconds(300);
    /// <summary>Voice questions within this gap continue the same conversation.</summary>
    internal static readonly TimeSpan SessionGap = TimeSpan.FromMinutes(30);
    internal const float SilencePeak = 0.002f;
    internal const int MaxSelectionChars = 8_000;
    /// <summary>What a selected-text question means when nothing (intelligible) was said.</summary>
    internal const string DefaultSelectionRequest = "Explain this simply.";
    /// <summary>What saying nothing means when GLINT can see the screen.</summary>
    public const string DefaultScreenRequest =
        "Look at my screen. If there's an error or problem, explain it simply and how to fix it; otherwise tell me what to do next here.";

    private CancellationTokenSource? _turn;
    private Task<ScreenShot?>? _screenshot;
    private ListenRequest? _request;
    private Guid? _conversationId;
    private DateTimeOffset _lastExchange;
    private bool _acting;
    private Task? _setup;

    public bool IsListening { get; private set; }

    /// <summary>Listening, thinking or speaking.</summary>
    public bool IsBusy => IsListening || _turn is not null;

    /// <summary>A voice exchange created or extended this conversation; the UI can refresh its history.</summary>
    public event EventHandler<Guid>? ConversationUpdated;

    /// <summary>The reply pointed at things on screen (all pointers so far, in step order). Raised while it streams.</summary>
    public event EventHandler<IReadOnlyList<ScreenPoint>>? PointRequested;

    /// <summary>Doing a task on the PC.</summary>
    public bool IsActing => _acting;

    /// <summary>Talk pressed: stop anything in progress and start recording, or, mid-task, just stop the task.
    /// <paramref name="request"/> adds context: highlighted text, or what silence means.</summary>
    public void BeginListening(ListenRequest? request = null)
    {
        if (_acting)
        {
            Interrupt();
            _acting = false;
            _ = RunTurnAsync(async ct => { await SayAsync("Okay, stopped.", ct); activity.Transition(AssistantState.Completed); });
            return;
        }
        Interrupt();
        if (IsListening) return;
        // Grab the screen first, before the orb moves or anything else changes on it.
        _screenshot = settings.Current.VoiceSeesScreen ? CaptureScreenAsync() : null;
        _request = request;
        try { microphone.Start(); }
        catch (VoiceUnavailableException ex)
        {
            (_screenshot, _request) = (null, null);
            _ = RunTurnAsync(ct => SayProblemAsync(ex.Message, ct));
            return;
        }
        IsListening = true;
        activity.Transition(AssistantState.Listening);
    }

    /// <summary>Talk released: transcribe, ask and answer out loud.</summary>
    public Task EndListeningAsync()
    {
        if (!IsListening) return Task.CompletedTask;
        IsListening = false;
        var (screenshot, request) = (_screenshot, _request);
        (_screenshot, _request) = (null, null);
        return RunTurnAsync(ct => AnswerAsync(screenshot, request, ct));
    }

    /// <summary>
    /// Says something GLINT brings up itself (a reminder). Returns false without speaking when GLINT is
    /// listening or mid-answer. Talking over it interrupts it like any reply.
    /// </summary>
    public async Task<bool> TryAnnounceAsync(string text)
    {
        if (IsBusy) return false;
        await RunTurnAsync(async ct =>
        {
            await SayAsync(text, ct);
            activity.Transition(AssistantState.Completed);
        });
        return true;
    }

    /// <summary>Stops speaking / thinking immediately.</summary>
    public void Interrupt()
    {
        try { _turn?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunTurnAsync(Func<CancellationToken, Task> body)
    {
        using var turn = new CancellationTokenSource();
        _turn = turn;
        try { await body(turn.Token); }
        catch (OperationCanceledException) when (turn.IsCancellationRequested) { }
        finally
        {
            if (_turn == turn) _turn = null;
            // An interrupted reply resets the shared state on its way out; keep showing that we're listening.
            if (IsListening) activity.Transition(AssistantState.Listening);
        }
    }

    private async Task AnswerAsync(Task<ScreenShot?>? screenshot, ListenRequest? request, CancellationToken ct)
    {
        activity.Transition(AssistantState.Thinking);
        try
        {
            var clip = await microphone.StopAsync(ct);
            var selection = request?.Selection is { } selectionTask ? (await selectionTask.WaitAsync(ct))?.Trim() : null;
            if (string.IsNullOrEmpty(selection)) selection = null;
            else if (selection.Length > MaxSelectionChars) selection = selection[..MaxSelectionChars];

            // With a selection, saying nothing still means something ("explain this").
            var fallback = request?.DefaultRequest ?? (selection is not null ? DefaultSelectionRequest : null);
            var spoke = clip.Duration >= MinClip && clip.Peak >= SilencePeak;
            if (!spoke && fallback is null)
            {
                if (clip.Duration < MinClip) activity.Transition(AssistantState.Idle);
                else await SayProblemAsync("I can't hear anything. Check that your mic is on and that Windows lets desktop apps use it.", ct);
                return;
            }

            var text = "";
            if (spoke)
            {
                // Still downloading the hearing model: say how far along, once, instead of freezing until it's done.
                if (speechToText.SetupProgress is { } progress)
                {
                    WatchSetup();
                    await SayAsync(SetupLine(progress), ct);
                    activity.Transition(AssistantState.Completed);
                    return;
                }
                text = (await speechToText.TranscribeAsync(clip, ct)).Trim();
            }
            // A held key with no words (the mic works, so it's deliberate) and the screen in view: "what's this?"
            if (text.Length == 0) text = fallback ?? (screenshot is not null ? DefaultScreenRequest : "");
            if (selection is not null) text += $"\n\nSelected text:\n\"\"\"\n{selection}\n\"\"\"";
            if (text.Length == 0) { activity.Transition(AssistantState.Idle); return; }

            var shot = screenshot is null ? null : await screenshot;
            await ReplyAsync(text, shot, ct);
        }
        catch (VoiceUnavailableException ex) { await SayProblemAsync(ex.Message, ct); }
        catch (AiProviderException ex) { await SayProblemAsync(ex.UserMessage, ct); }
        catch (ConversationBusyException) { await SayProblemAsync("I'm still answering in the chat window. Give me a second.", ct); }
    }

    internal static string SetupLine(double progress)
    {
        var percent = (int)Math.Floor(progress * 100);
        return percent < 1
            ? "One sec, I'm setting up my hearing for the first time. It's a one-time download; I'll tell you when I'm ready."
            : $"Still setting up my hearing: {percent}% done. I'll tell you when I'm ready.";
    }

    /// <summary>Follows the model download in the background and says when GLINT can hear (or why it can't).</summary>
    private void WatchSetup()
    {
        if (_setup is { IsCompleted: false }) return;
        _setup = WatchSetupAsync();
    }

    private async Task WatchSetupAsync()
    {
        string line;
        try
        {
            await speechToText.WarmUpAsync();
            line = "All set, I can hear you now. Hold the key and talk to me.";
        }
        catch (VoiceUnavailableException ex) { line = ex.Message; }
        catch (OperationCanceledException) { return; } // GLINT is closing
        await TryAnnounceAsync(line);
    }

    private async Task ReplyAsync(string text, ScreenShot? shot, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (_conversationId is null || now - _lastExchange > SessionGap)
            _conversationId = (await conversations.CreateConversationAsync(text, ct)).Id;
        _lastExchange = now;
        var id = _conversationId.Value;

        var sentences = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var speaking = SpeakAllAsync(sentences.Reader, ct);
        var chunker = new SentenceChunker();
        var reply = new StringBuilder();
        try
        {
            var options = new ReplyOptions(shot is null ? [] : [shot.Image], Spoken: true, CanAct: CanAct, CanOpen: opener?.Enabled == true,
                Apps: opener?.Enabled == true ? await opener.InstalledAppsAsync(ct) : null);
            var pointed = 0;
            await foreach (var delta in conversations.StreamReplyAsync(id, text, options, ct))
            {
                reply.Append(delta);
                foreach (var sentence in chunker.Append(delta)) sentences.Writer.TryWrite(sentence);
                // Point as soon as a pointer is complete, so the marker appears while GLINT is saying it.
                if (shot is not null && delta.Contains(']', StringComparison.Ordinal)
                    && PointMarkers.Parse(reply.ToString(), shot) is { } points && points.Count > pointed)
                {
                    pointed = points.Count;
                    PointRequested?.Invoke(this, points);
                }
            }
            if (chunker.Flush() is { } rest) sentences.Writer.TryWrite(rest);
            if (opener is not null && await opener.OpenAsync(reply.ToString(), text, ct, handsWillAct: CanAct) is { } opened)
            {
                sentences.Writer.TryWrite(opened.Say);
                await conversations.AppendNoteAsync(id, opened.Note, CancellationToken.None);
            }
            // A reply that only pointed or said it would act still gets the job done: the request goes to the hands.
            var full = reply.ToString();
            if (CanAct && (TaskMarker.Find(full) ?? TaskMarker.NamedPlay(text, full) ?? TaskMarker.Implied(text, full)) is { } task)
                await ActAsync(id, task, sentences.Writer, ct);
        }
        finally
        {
            sentences.Writer.TryComplete();
            ConversationUpdated?.Invoke(this, id);
        }
        // A drafted message (birthday wish, text) goes straight to the clipboard, ready to paste.
        if (ExtractDraft(reply.ToString()) is { } draft && !clipboard.TrySetText(draft)) LogClipboardBusy(logger);
        activity.Transition(AssistantState.Responding); // the text is done; the voice usually isn't
        await speaking;
        activity.Transition(AssistantState.Completed);
    }

    private bool CanAct => agent is not null && settings.Current.AllowControl;

    /// <summary>Carries out a task the reply handed over, speaking progress and the result, and notes the result in the conversation.</summary>
    private async Task ActAsync(Guid id, string task, ChannelWriter<string> speech, CancellationToken ct)
    {
        _acting = true;
        try
        {
            var result = await agent!.RunAsync(task,
                line => { if (SentenceChunker.ForSpeech(line) is { Length: > 0 } s) speech.TryWrite(s); },
                p => PointRequested?.Invoke(this, [p]), ct);
            speech.TryWrite(SentenceChunker.ForSpeech(result.Message));
            await conversations.AppendNoteAsync(id, result.Message, CancellationToken.None);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await conversations.AppendNoteAsync(id, "(Stopped: the user asked me to stop.)", CancellationToken.None);
            throw;
        }
        finally { _acting = false; }
    }

    /// <summary>The lines the model marked as a message for the user to send, without the marker; null if none.</summary>
    internal static string? ExtractDraft(string reply)
    {
        var lines = reply.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith(GlintPersona.DraftLinePrefix, StringComparison.Ordinal))
            .Select(l => l[GlintPersona.DraftLinePrefix.Length..].Trim())
            .ToList();
        var draft = string.Join('\n', lines).Trim();
        return draft.Length == 0 ? null : draft;
    }

    private async Task SpeakAllAsync(ChannelReader<string> sentences, CancellationToken ct)
    {
        // Each sentence reaches the voice as soon as it exists, so a slower voice can make it while earlier ones play.
        var queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var sentence in sentences.ReadAllAsync(ct))
                {
                    textToSpeech.Prepare(sentence);
                    queue.Writer.TryWrite(sentence);
                }
            }
            catch (OperationCanceledException) { }
            finally { queue.Writer.TryComplete(); }
        }, CancellationToken.None);
        await foreach (var sentence in queue.Reader.ReadAllAsync(ct))
        {
            try { await textToSpeech.SpeakAsync(sentence, ct); }
            catch (VoiceUnavailableException ex)
            {
                LogSpeechFailed(logger, ex); // the reply is still in the chat history
                return;
            }
        }
    }

    private async Task SayAsync(string text, CancellationToken ct)
    {
        activity.Transition(AssistantState.Responding);
        await textToSpeech.SpeakAsync(text, ct);
    }

    private async Task SayProblemAsync(string message, CancellationToken ct)
    {
        LogProblem(logger, message);
        activity.Transition(AssistantState.Error);
        try { await textToSpeech.SpeakAsync(message, ct); }
        catch (VoiceUnavailableException ex) { LogSpeechFailed(logger, ex); }
    }

    private async Task<ScreenShot?> CaptureScreenAsync()
    {
        try { return await screen.CaptureScreenAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogCaptureFailed(logger, ex); // answering without the screen beats not answering
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Voice turn problem: {Message}")]
    private static partial void LogProblem(ILogger logger, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Text-to-speech failed")]
    private static partial void LogSpeechFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't copy a drafted message: clipboard busy")]
    private static partial void LogClipboardBusy(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Screen capture failed")]
    private static partial void LogCaptureFailed(ILogger logger, Exception ex);
}
