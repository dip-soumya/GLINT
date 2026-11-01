using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Infrastructure.AI.Gemini;
using GLINT.Infrastructure.Configuration;
using GLINT.Infrastructure.Database;
using GLINT.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure;

public sealed record GlintPaths(string DataDirectory)
{
    public static GlintPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GLINT"));

    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public string DatabaseFile => Path.Combine(DataDirectory, "glint.db");
    public string SecretsDirectory => Path.Combine(DataDirectory, "secrets");
}

public static class ServiceCollectionExtensions
{
    /// <summary>Composition of Core services with their Infrastructure implementations.</summary>
    public static IServiceCollection AddGlint(this IServiceCollection services, GlintPaths paths)
    {
        Directory.CreateDirectory(paths.DataDirectory);
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISettingsStore>(sp => new JsonSettingsStore(paths.SettingsFile, sp.GetRequiredService<ILogger<JsonSettingsStore>>()));
        services.AddSingleton<ISecretProtector>(_ => OperatingSystem.IsWindows() ? new DpapiSecretProtector() : new UnavailableSecretProtector());
        services.AddSingleton<ISecretStore>(sp => new ProtectedFileSecretStore(paths.SecretsDirectory, sp.GetRequiredService<ISecretProtector>()));
        services.AddSingleton(_ => new SqliteDatabase(paths.DatabaseFile));
        services.AddSingleton<IConversationStore, SqliteConversationStore>();
        services.AddSingleton<IChatModel>(sp => new GeminiChatModel(GeminiChatModel.CreateHttpClient(),
            sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<ILogger<GeminiChatModel>>()));
        services.AddSingleton<IAssistantActivity, AssistantActivity>();
        services.AddSingleton<ConversationService>();
        return services;
    }
}
