using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure.Configuration;

/// <summary>Non-secret preferences in a JSON file. Writes are atomic (temp file + rename) so a crash can't corrupt them.</summary>
public sealed partial class JsonSettingsStore : ISettingsStore, IDisposable
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile GlintSettings _current;

    public JsonSettingsStore(string path, ILogger<JsonSettingsStore> logger)
    {
        _path = path;
        _current = Load(path, logger);
    }

    public GlintSettings Current => _current;
    public void Dispose() => _gate.Dispose();
    public event EventHandler<GlintSettings>? Changed;

    public async Task SaveAsync(GlintSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalize();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(fs, normalized, SettingsJson.Default.GlintSettings, ct).ConfigureAwait(false);
            File.Move(tmp, _path, overwrite: true);
            _current = normalized;
        }
        finally { _gate.Release(); }
        Changed?.Invoke(this, normalized);
    }

    private static GlintSettings Load(string path, ILogger logger)
    {
        if (!File.Exists(path)) return new GlintSettings();
        try
        {
            // The generated reader sets every init property, so a key missing from an older file would become false/0
            // instead of its default (AllowControl = true was lost that way). Lay the saved values over the defaults first.
            using var fs = File.OpenRead(path);
            if (JsonNode.Parse(fs) is not JsonObject saved) return new GlintSettings();
            var merged = JsonSerializer.SerializeToNode(new GlintSettings(), SettingsJson.Default.GlintSettings)!.AsObject();
            foreach (var (key, value) in saved) merged[key] = value?.DeepClone();
            return (merged.Deserialize(SettingsJson.Default.GlintSettings) ?? new GlintSettings()).Normalize();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Keep the broken file for inspection instead of silently overwriting the user's settings.
            LogCorrupt(logger, ex, path);
            try { File.Copy(path, path + ".bad", overwrite: true); } catch (IOException) { }
            return new GlintSettings();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings file {Path} unreadable; using defaults (copy saved as .bad)")]
    private static partial void LogCorrupt(ILogger logger, Exception ex, string path);
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(GlintSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
