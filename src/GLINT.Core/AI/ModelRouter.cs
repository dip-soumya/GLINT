using System.Runtime.CompilerServices;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.AI;

/// <summary>
/// Free-first routing between a cloud model and a local one.
/// Models named <c>local:&lt;name&gt;</c> go straight to the local provider. Everything else goes to the cloud: when the
/// model is busy (overloaded, rate-limited, too slow) the <see cref="GlintSettings.BackupModels"/> are tried in turn, then
/// <see cref="GlintSettings.LocalModel"/> for any transient failure (no key, offline, down). Only failures before any
/// output switch models, so a mid-stream failure never duplicates text.
/// </summary>
public sealed partial class ModelRouter(IChatModel cloud, IChatModel local, ISettingsStore settings, ILogger<ModelRouter> logger) : IChatModel
{
    public const string LocalPrefix = "local:";

    public string ProviderName => cloud.ProviderName;

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Model.StartsWith(LocalPrefix, StringComparison.Ordinal))
        {
            await foreach (var chunk in local.StreamAsync(request with { Model = request.Model[LocalPrefix.Length..] }, cancellationToken))
                yield return chunk;
            yield break;
        }

        var fallback = settings.Current.LocalModel;
        string[] models = [request.Model, .. GlintSettings.BackupModels.Where(m => m != request.Model)];
        for (var i = 0; i < models.Length; i++)
        {
            await using var stream = cloud.StreamAsync(request with { Model = models[i] }, cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool more;
            try { more = await stream.MoveNextAsync(); }
            catch (AiProviderException ex) when (i < models.Length - 1 && IsBusy(ex.Kind))
            {
                LogFallback(logger, cloud.ProviderName, ex.Kind, "a backup cloud model");
                continue;
            }
            catch (AiProviderException ex) when (fallback is not null && CanFallBack(ex.Kind))
            {
                LogFallback(logger, cloud.ProviderName, ex.Kind, "the local model");
                break;
            }
            for (; more; more = await stream.MoveNextAsync())
                yield return stream.Current;
            yield break;
        }

        await foreach (var chunk in local.StreamAsync(request with { Model = fallback! }, cancellationToken))
            yield return chunk;
    }

    /// <summary>Another cloud model may well answer: load and quotas are per model.</summary>
    internal static bool IsBusy(AiErrorKind kind) => kind is AiErrorKind.RateLimited or AiErrorKind.Unavailable or AiErrorKind.Timeout;

    /// <summary>Cloud models, plus installed local models as <c>local:&lt;name&gt;</c> when the local provider is running.</summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> localModels = [];
        try { localModels = await local.ListModelsAsync(cancellationToken); }
        catch (AiProviderException ex) { LogLocalUnavailable(logger, ex.Kind); }
        // Cloud errors propagate: Settings uses this call to validate the API key.
        var cloudModels = await cloud.ListModelsAsync(cancellationToken);
        return [.. cloudModels, .. localModels.Select(m => LocalPrefix + m)];
    }

    internal static bool CanFallBack(AiErrorKind kind) => kind is AiErrorKind.MissingApiKey or AiErrorKind.RateLimited
        or AiErrorKind.Unavailable or AiErrorKind.Network or AiErrorKind.Timeout;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} failed ({Kind}); trying {Next}")]
    private static partial void LogFallback(ILogger logger, string provider, AiErrorKind kind, string next);

    [LoggerMessage(Level = LogLevel.Information, Message = "Local model provider unavailable ({Kind})")]
    private static partial void LogLocalUnavailable(ILogger logger, AiErrorKind kind);
}
