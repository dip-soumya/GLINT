using GLINT.Core.AI;

namespace GLINT.Core.Conversations;

/// <summary>Complete = finished normally; Interrupted = user stopped or an error cut the stream.</summary>
public enum MessageStatus { Complete, Interrupted }

public sealed record StoredMessage(long Id, Guid ConversationId, ChatRole Role, string Text, MessageStatus Status, DateTimeOffset CreatedAt);

/// <summary>How a single reply is produced. <paramref name="Spoken"/> asks for short, Markdown-free text meant to be read aloud;
/// <paramref name="CanAct"/> lets the reply hand a task to the computer agent; <paramref name="CanOpen"/> lets it open apps, sites and files.</summary>
/// <param name="Apps">Apps installed on this PC, so the reply picks the app over its website.</param>
public sealed record ReplyOptions(IReadOnlyList<ImagePart> Images, bool Spoken = false, bool CanAct = false, bool CanOpen = false,
    IReadOnlyList<string>? Apps = null)
{
    public static ReplyOptions Default { get; } = new([]);
}

/// <summary>Only one reply streams at a time (chat window and voice share the model).</summary>
public sealed class ConversationBusyException() : InvalidOperationException("A reply is already in progress.");

public sealed record ConversationSummary(Guid Id, string Title, DateTimeOffset UpdatedAt);

public interface IConversationStore
{
    Task<ConversationSummary> CreateAsync(string title, CancellationToken ct = default);
    Task<IReadOnlyList<ConversationSummary>> ListAsync(int limit, CancellationToken ct = default);
    /// <summary>Returns the newest <paramref name="limit"/> messages in chronological order.</summary>
    Task<IReadOnlyList<StoredMessage>> GetMessagesAsync(Guid conversationId, int limit, CancellationToken ct = default);
    /// <summary>The user's own messages across all conversations, newest first, optionally only those since a time.</summary>
    Task<IReadOnlyList<StoredMessage>> GetUserMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct = default);
    Task<StoredMessage> AppendMessageAsync(Guid conversationId, ChatRole role, string text, MessageStatus status, CancellationToken ct = default);
    Task RenameAsync(Guid conversationId, string title, CancellationToken ct = default);
    /// <summary>Private (listener-mode) conversations go to the local model when one is set up.</summary>
    Task<bool> IsPrivateAsync(Guid conversationId, CancellationToken ct = default);
    Task SetPrivateAsync(Guid conversationId, bool isPrivate, CancellationToken ct = default);
    Task DeleteAsync(Guid conversationId, CancellationToken ct = default);
}
