using System.Runtime.CompilerServices;
using System.Text;
using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Personality;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Conversations;

/// <summary>
/// Phase 1 orchestrator: persist user turn → assemble bounded context → stream model reply → persist reply.
/// Phase 3 inserts permission validation and tool execution between "reason" and "respond" here.
/// </summary>
public sealed partial class ConversationService(
    IChatModel model,
    IConversationStore store,
    ISettingsStore settings,
    IAssistantActivity activity,
    TimeProvider time,
    ILogger<ConversationService> logger)
{
    public const int MaxUserMessageLength = 32_000;
    internal const int HistoryMessageLimit = 40;
    internal const int HistoryCharBudget = 60_000;
    private const int TitleLength = 48;

    private int _busy;

    public Task<ConversationSummary> CreateConversationAsync(string firstMessage, CancellationToken ct = default)
        => store.CreateAsync(DeriveTitle(firstMessage), ct);

    /// <summary>
    /// Streams the assistant reply as text deltas. Partial replies are persisted as Interrupted if the
    /// stream is cancelled, abandoned or fails. Provider failures surface as <see cref="AiProviderException"/>.
    /// </summary>
    public async IAsyncEnumerable<string> StreamReplyAsync(
        Guid conversationId, string userText, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var text = ValidateUserText(userText);
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            throw new InvalidOperationException("A reply is already in progress.");

        var reply = new StringBuilder();
        var completed = false;
        var persistAttempted = false;
        try
        {
            activity.Transition(AssistantState.Thinking);
            await store.AppendMessageAsync(conversationId, ChatRole.User, text, MessageStatus.Complete, ct);
            var history = BuildHistory(await store.GetMessagesAsync(conversationId, HistoryMessageLimit, ct), HistoryCharBudget);

            var s = settings.Current;
            var request = new ChatRequest(s.Model, GlintPersona.BuildSystemInstruction(s, time.GetLocalNow()), history,
                new GenerationOptions(Temperature: s.Temperature));

            FinishReason? finish = null;
            await foreach (var chunk in model.StreamAsync(request, ct))
            {
                finish = chunk.FinishReason ?? finish;
                if (string.IsNullOrEmpty(chunk.TextDelta)) continue;
                if (reply.Length == 0) activity.Transition(AssistantState.Responding);
                reply.Append(chunk.TextDelta);
                yield return chunk.TextDelta;
            }

            if (reply.Length == 0)
                throw new AiProviderException(finish == FinishReason.Safety ? AiErrorKind.ContentBlocked : AiErrorKind.Unknown,
                    "The model returned an empty response.");

            persistAttempted = true;
            await store.AppendMessageAsync(conversationId, ChatRole.Assistant, reply.ToString(), MessageStatus.Complete, CancellationToken.None);
            completed = true;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
            activity.Transition(completed ? AssistantState.Completed : ct.IsCancellationRequested ? AssistantState.Idle : AssistantState.Error);
            if (!persistAttempted && reply.Length > 0)
            {
                try
                {
                    // CancellationToken.None: a partial reply must be saved even when the user pressed Stop.
                    await store.AppendMessageAsync(conversationId, ChatRole.Assistant, reply.ToString(),
                        MessageStatus.Interrupted, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    LogPartialSaveFailed(logger, ex, conversationId);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to persist partial assistant reply for {ConversationId}")]
    private static partial void LogPartialSaveFailed(ILogger logger, Exception ex, Guid conversationId);

    internal static string ValidateUserText(string? userText)
    {
        var text = userText?.Trim();
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Message is empty.", nameof(userText));
        if (text.Length > MaxUserMessageLength)
            throw new ArgumentException($"Message exceeds {MaxUserMessageLength:N0} characters.", nameof(userText));
        return text;
    }

    internal static string DeriveTitle(string firstMessage)
    {
        var t = string.Join(' ', firstMessage.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length == 0) return "New conversation";
        return t.Length <= TitleLength ? t : string.Concat(t.AsSpan(0, TitleLength - 1).TrimEnd(), "…");
    }

    /// <summary>
    /// O(n): keeps the newest messages within <paramref name="charBudget"/>, merges consecutive same-role turns
    /// (e.g. a user retry after a failed reply), and guarantees the history starts with a user turn.
    /// </summary>
    internal static IReadOnlyList<ChatMessage> BuildHistory(IReadOnlyList<StoredMessage> messages, int charBudget)
    {
        var start = messages.Count;
        for (var used = 0; start > 0; start--)
        {
            used += messages[start - 1].Text.Length;
            if (used > charBudget && start < messages.Count) break;
        }
        while (start < messages.Count && messages[start].Role != ChatRole.User) start++;

        var result = new List<ChatMessage>(messages.Count - start);
        var sb = new StringBuilder();
        for (var i = start; i < messages.Count; i++)
        {
            var m = messages[i];
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append(m.Text);
            if (i + 1 == messages.Count || messages[i + 1].Role != m.Role)
            {
                result.Add(ChatMessage.FromText(m.Role, sb.ToString()));
                sb.Clear();
            }
        }
        return result;
    }
}
