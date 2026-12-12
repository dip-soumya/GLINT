using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Infrastructure.AI.Gemini;
using GLINT.Infrastructure.AI.Ollama;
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
        services.AddSingleton(sp => new GeminiChatModel(GeminiChatModel.CreateHttpClient(),
            sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<ILogger<GeminiChatModel>>()));
        services.AddSingleton<Core.Web.IWebSearch>(sp => new Web.DuckDuckGoSearch(Web.DuckDuckGoSearch.CreateHttpClient(),
            sp.GetRequiredService<ILogger<Web.DuckDuckGoSearch>>()));
        services.AddSingleton<Core.Web.IWeather>(sp => new Web.OpenMeteoWeather(Web.DuckDuckGoSearch.CreateHttpClient(),
            sp.GetRequiredService<ILogger<Web.OpenMeteoWeather>>()));
        services.AddSingleton(sp => new OllamaChatModel(OllamaChatModel.CreateHttpClient(), sp.GetRequiredService<ILogger<OllamaChatModel>>()));
        services.AddSingleton<IChatModel>(sp => new ModelRouter(sp.GetRequiredService<GeminiChatModel>(), sp.GetRequiredService<OllamaChatModel>(),
            sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ILogger<ModelRouter>>()));
        services.AddSingleton<IAssistantActivity, AssistantActivity>();
        // Off Windows there's no DPAPI: memories are stored as plain text rather than not at all.
        services.AddSingleton(_ => OperatingSystem.IsWindows() ? new FieldCipher(new DpapiSecretProtector()) : FieldCipher.None);
        services.AddSingleton<IMemoryStore>(sp => new SqliteMemoryStore(sp.GetRequiredService<SqliteDatabase>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<FieldCipher>()));
        services.AddSingleton<MemoryService>();
        services.AddSingleton<IPersonalMemory>(sp => sp.GetRequiredService<MemoryService>());
        services.AddSingleton<IDailyBriefings, DailyBriefings>();
        services.AddSingleton<ReminderService>(); // needs IReminderDelivery + IUserPresence from the host
        services.AddSingleton<Core.Focus.FocusService>(); // needs IReminderDelivery + IForegroundWatcher from the host
        services.AddSingleton<ConversationService>();
        return services;
    }
}
