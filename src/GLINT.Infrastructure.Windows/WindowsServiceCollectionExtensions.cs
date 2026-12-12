using GLINT.Core.Agent;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using GLINT.Infrastructure.Windows.Audio;
using GLINT.Infrastructure.Windows.Control;
using GLINT.Infrastructure.Windows.Screen;
using GLINT.Infrastructure.Windows.Speech;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GLINT.Infrastructure.Windows;

public static class WindowsServiceCollectionExtensions
{
    /// <summary>Voice, screen and PC-control adapters. Call after <c>AddGlint</c>.</summary>
    public static IServiceCollection AddGlintWindows(this IServiceCollection services, GlintPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        services.AddSingleton<IMicrophone, NAudioMicrophone>();
        services.AddSingleton<ISpeechToText>(sp => new WhisperSpeechToText(Path.Combine(paths.DataDirectory, "models"),
            sp.GetRequiredService<ILogger<WhisperSpeechToText>>()));
        services.AddSingleton<WindowsTextToSpeech>();
        services.AddSingleton<ITextToSpeech>(sp => new KokoroTextToSpeech(sp.GetRequiredService<WindowsTextToSpeech>(),
            sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ILogger<KokoroTextToSpeech>>(),
            Path.Combine(paths.DataDirectory, "voice", KokoroTextToSpeech.ModelFolder)));
        services.AddSingleton<IScreenCapture, ScreenCapture>();
        services.AddSingleton<IComputer, WindowsComputer>();
        services.AddSingleton<IMediaControl, WindowsMedia>();
        services.AddSingleton<IActionApproval, MessageBoxApproval>();
        services.AddSingleton<ComputerAgent>();
        services.AddSingleton<Opener>(); // also [[find:]] file search and [[media:]]
        services.AddSingleton<VoiceAssistant>();
        services.AddSingleton<IUserPresence, WindowsUserPresence>();
        services.AddSingleton<Core.Focus.IForegroundWatcher, WindowsForegroundWatcher>();
        services.AddSingleton<IAutoStart>(_ => new RegistryAutoStart(Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot determine GLINT's executable path.")));
        return services;
    }
}
