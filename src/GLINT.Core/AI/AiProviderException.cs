namespace GLINT.Core.AI;

public enum AiErrorKind { MissingApiKey, Authentication, RateLimited, InvalidRequest, ContentBlocked, Unavailable, Network, Timeout, Unknown }

/// <summary>Normalised provider failure. <see cref="UserMessage"/> is safe to show in the UI (never contains secrets).</summary>
public sealed class AiProviderException(AiErrorKind kind, string message, Exception? inner = null, string? userMessage = null)
    : Exception(message, inner)
{
    public AiErrorKind Kind { get; } = kind;

    public string UserMessage => userMessage ?? Kind switch
    {
        AiErrorKind.MissingApiKey => "No Gemini API key is configured. Add one in Settings.",
        AiErrorKind.Authentication => "The API key was rejected. Check it in Settings.",
        AiErrorKind.RateLimited => "Rate limit reached. Wait a moment and try again.",
        AiErrorKind.InvalidRequest => $"The request was rejected: {Message}",
        AiErrorKind.ContentBlocked => "The response was blocked by the provider's safety filters.",
        AiErrorKind.Unavailable => "The AI service is temporarily unavailable. Try again shortly.",
        AiErrorKind.Network => "Couldn't reach the AI service. Check your connection.",
        AiErrorKind.Timeout => "The AI service took too long to respond.",
        _ => "Something went wrong talking to the AI service."
    };

    public bool IsTransient => Kind is AiErrorKind.RateLimited or AiErrorKind.Unavailable or AiErrorKind.Network or AiErrorKind.Timeout;
}
