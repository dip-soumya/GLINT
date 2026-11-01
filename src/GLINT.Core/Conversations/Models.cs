using GLINT.Core.AI;

namespace GLINT.Core.Conversations;

/// <summary>Complete = finished normally; Interrupted = user stopped or an error cut the stream.</summary>
public enum MessageStatus { Complete, Interrupted }

public sealed record StoredMessage(long Id, Guid ConversationId, ChatRole Role, string Text, MessageStatus Status, DateTimeOffset CreatedAt);

public sealed record ConversationSummary(Guid Id, string Title, DateTimeOffset UpdatedAt);

public interface IConversationStore
{
    Task<ConversationSummary> CreateAsync(string title, CancellationToken ct = default);
    Task<IReadOnlyList<ConversationSummary>> ListAsync(int limit, CancellationToken ct = default);
    /// <summary>Returns the newest <paramref name="limit"/> messages in chronological order.</summary>
    Task<IReadOnlyList<StoredMessage>> GetMessagesAsync(Guid conversationId, int limit, CancellationToken ct = default);
    Task<StoredMessage> AppendMessageAsync(Guid conversationId, ChatRole role, string text, MessageStatus status, CancellationToken ct = default);
    Task RenameAsync(Guid conversationId, string title, CancellationToken ct = default);
    Task DeleteAsync(Guid conversationId, CancellationToken ct = default);
}
