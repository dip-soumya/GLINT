namespace GLINT.Core.AI;

/// <summary>Who authored a message. Provider adapters map these to their own role names.</summary>
public enum ChatRole { User, Assistant }

/// <summary>A piece of message content. Text today; images are already supported for Phase 2 (screen context).</summary>
public abstract record ContentPart;
public sealed record TextPart(string Text) : ContentPart;
public sealed record ImagePart(ReadOnlyMemory<byte> Data, string MimeType) : ContentPart;

public sealed record ChatMessage(ChatRole Role, IReadOnlyList<ContentPart> Parts)
{
    public static ChatMessage FromText(ChatRole role, string text) => new(role, [new TextPart(text)]);
}

/// <param name="JsonOutput">Ask the provider for a single JSON object (structured extraction).</param>
public sealed record GenerationOptions(double? Temperature = null, int? MaxOutputTokens = null, bool JsonOutput = false);

public sealed record ChatRequest(
    string Model,
    string? SystemInstruction,
    IReadOnlyList<ChatMessage> Messages,
    GenerationOptions? Options = null);

public enum FinishReason { Stop, MaxTokens, Safety, Other }

public sealed record TokenUsage(int PromptTokens, int OutputTokens);

/// <summary>One streamed event: a text delta, and/or terminal metadata on the final chunk.</summary>
public sealed record ChatStreamChunk(string? TextDelta, FinishReason? FinishReason = null, TokenUsage? Usage = null);

/// <summary>
/// Provider-agnostic chat model. Implementations must honour cancellation promptly and
/// throw <see cref="AiProviderException"/> for every provider/network failure.
/// </summary>
public interface IChatModel
{
    string ProviderName { get; }
    IAsyncEnumerable<ChatStreamChunk> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default);
    /// <summary>Lists models usable for chat. Doubles as an API-key validity check.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default);
}
