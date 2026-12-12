using System.Text.Json.Serialization;

namespace GLINT.Infrastructure.AI.Ollama;

// Wire format for Ollama's local REST API (/api/chat, /api/tags). Kept internal to this folder.
internal sealed record OllamaChatRequest(string Model, List<OMessage> Messages, bool Stream, OOptions? Options, string? Format = null);
internal sealed record OMessage(string Role, string Content, List<string>? Images = null);
internal sealed record OOptions(double? Temperature, [property: JsonPropertyName("num_predict")] int? NumPredict);

internal sealed record OChatChunk(
    OMessage? Message,
    bool Done,
    [property: JsonPropertyName("done_reason")] string? DoneReason,
    [property: JsonPropertyName("prompt_eval_count")] int PromptEvalCount,
    [property: JsonPropertyName("eval_count")] int EvalCount,
    string? Error);

internal sealed record OError(string? Error);
internal sealed record OTags(List<OTag>? Models);
internal sealed record OTag(string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OllamaChatRequest))]
[JsonSerializable(typeof(OChatChunk))]
[JsonSerializable(typeof(OError))]
[JsonSerializable(typeof(OTags))]
internal sealed partial class OllamaJson : JsonSerializerContext;
