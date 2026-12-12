using System.Text.Json.Serialization;

namespace GLINT.Infrastructure.AI.Gemini;

// Wire format for the Gemini REST API (v1beta). Kept internal: nothing outside this folder sees Gemini types.
internal sealed record GeminiRequest(List<GContent> Contents, GContent? SystemInstruction, GGenerationConfig? GenerationConfig);
internal sealed record GContent(string? Role, List<GPart> Parts);
internal sealed record GPart(string? Text = null, GInlineData? InlineData = null, bool? Thought = null);
internal sealed record GInlineData(string MimeType, string Data);
internal sealed record GGenerationConfig(double? Temperature, int? MaxOutputTokens, string? ResponseMimeType = null);

internal sealed record GResponse(List<GCandidate>? Candidates, GPromptFeedback? PromptFeedback, GUsage? UsageMetadata, GErrorBody? Error = null);
internal sealed record GCandidate(GContent? Content, string? FinishReason);
internal sealed record GPromptFeedback(string? BlockReason);
internal sealed record GUsage(int PromptTokenCount, int CandidatesTokenCount);

internal sealed record GErrorEnvelope(GErrorBody? Error);
internal sealed record GErrorBody(int Code, string? Message, string? Status);

internal sealed record GModelList(List<GModel>? Models, string? NextPageToken);
internal sealed record GModel(string Name, List<string>? SupportedGenerationMethods);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GeminiRequest))]
[JsonSerializable(typeof(GResponse))]
[JsonSerializable(typeof(GErrorEnvelope))]
[JsonSerializable(typeof(GModelList))]
internal sealed partial class GeminiJson : JsonSerializerContext;
