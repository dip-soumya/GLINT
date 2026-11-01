using GLINT.App.Shell;
using GLINT.Core.Settings;
using GLINT.Infrastructure;
using GLINT.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace GLINT.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private DispatcherQueue? _dispatcher;
    private MainWindow? _main;
    private OrbWindow? _orb;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    public static new App Current => (App)Application.Current;
    public bool IsExiting { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _services = new ServiceCollection()
            .AddLogging(b => b.AddDebug().SetMinimumLevel(LogLevel.Information))
            .AddGlint(GlintPaths.Default)
            .AddSingleton<ChatViewModel>()
            .AddSingleton<ShellViewModel>()
            .AddSingleton<SettingsViewModel>()
            .AddSingleton<MainWindow>()
            .AddSingleton<OrbWindow>()
            .BuildServiceProvider();

        _main = _services.GetRequiredService<MainWindow>();
        _orb = _services.GetRequiredService<OrbWindow>();
        _main.Activate();
        var settings = _services.GetRequiredService<ISettingsStore>();
        if (settings.Current.ShowOrb) _orb.Show();
        settings.Changed += (_, s) => _dispatcher.TryEnqueue(() => SetOrbVisible(s.ShowOrb));
    }

    public bool IsOrbVisible => _orb?.AppWindow.IsVisible == true;

    public void ToggleMainWindow()
    {
        if (_main is null) return;
        if (_main.AppWindow.IsVisible && _main.IsForeground) _main.AppWindow.Hide();
        else _main.BringToFront();
    }

    public void ShowMainWindow(bool openSettings = false)
    {
        _main?.BringToFront();
        if (openSettings) _main?.OpenSettings();
    }

    public void SetOrbVisible(bool visible)
    {
        if (visible) _orb?.Show(); else _orb?.AppWindow.Hide();
    }

    internal void OnRedirectedActivation() => _dispatcher?.TryEnqueue(() => ShowMainWindow());

    public void Quit()
    {
        IsExiting = true;
        _orb?.Close();
        _main?.Close();
        _services?.Dispose();
        Exit();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // Write a crash record (no secrets are ever held in exception messages) so failures are diagnosable.
        try
        {
            var dir = Path.Combine(GlintPaths.Default.DataDirectory, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTimeOffset.Now:O}] {e.Exception}\n\n");
        }
        catch (IOException) { }
        _services?.GetService<ILoggerFactory>()?.CreateLogger<App>().LogCritical(e.Exception, "Unhandled UI exception");
    }
}
