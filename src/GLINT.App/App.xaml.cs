using GLINT.App.Shell;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using GLINT.Infrastructure;
using GLINT.Infrastructure.Windows;
using GLINT.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace GLINT.App;

public partial class App : Application, IReminderDelivery
{
    private Action? _stopReminders;
    private ServiceProvider? _services;
    private DispatcherQueue? _dispatcher;
    private MainWindow? _main;
    private OrbWindow? _orb;
    private CompanionCursor? _companion;
    private Action? _stopVoice;
    private TrayIcon? _tray;
    private bool _toldAboutTray;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    public static new App Current => (App)Application.Current;

    /// <summary>For pickers and dialogs that need an owner window.</summary>
    public nint MainWindowHandle => _main is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(_main);
    public bool IsExiting { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _services = new ServiceCollection()
            .AddLogging(b => b.AddDebug().SetMinimumLevel(LogLevel.Information))
            .AddGlint(GlintPaths.Default)
            .AddGlintWindows(GlintPaths.Default)
            .AddSingleton<IReminderDelivery>(this)
            .AddSingleton<IClipboard, AppClipboard>()
            .AddSingleton<ChatViewModel>()
            .AddSingleton<ShellViewModel>()
            .AddSingleton<SettingsViewModel>()
            .AddSingleton<MemoryViewModel>()
            .AddSingleton<MainWindow>()
            .AddSingleton<OrbWindow>()
            .BuildServiceProvider();

        _main = _services.GetRequiredService<MainWindow>();
        _orb = _services.GetRequiredService<OrbWindow>();
        NativeMethods.ExcludeFromCapture(_orb.Handle);
        // Sign-in launches start quietly: just the orb and the tray icon.
        if (!Environment.GetCommandLineArgs().Contains(IAutoStart.BackgroundArgument)) _main.Activate();
        var settings = _services.GetRequiredService<ISettingsStore>();
        // The orb window stays alive even when hidden: hotkeys and the tray icon hang off its handle.
        _companion = new CompanionCursor(_dispatcher, _services.GetRequiredService<Core.Assistant.IAssistantActivity>(), settings,
            _services.GetRequiredService<Core.Focus.FocusService>(), _services.GetRequiredService<IUserPresence>(),
            _services.GetRequiredService<Core.Focus.IForegroundWatcher>());
        ApplyPresence(settings.Current);
        settings.Changed += (_, s) => _dispatcher.TryEnqueue(() => ApplyPresence(s));
        StartTray();
        StartVoice();
        var reminders = _services.GetRequiredService<ReminderService>();
        var focus = _services.GetRequiredService<Core.Focus.FocusService>();
        var lifetime = new CancellationTokenSource();
        _stopReminders = lifetime.Cancel;
        _ = Task.Run(() => reminders.RunAsync(lifetime.Token));
        _ = Task.Run(() => focus.RunAsync(lifetime.Token));
    }

    Task<bool> IReminderDelivery.TrySpeakAsync(string text, CancellationToken ct)
    {
        // VoiceAssistant is UI-thread-only; hop over and report whether it could speak.
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var voice = _services!.GetRequiredService<VoiceAssistant>();
        if (!_dispatcher!.TryEnqueue(async () =>
            {
                if (voice.IsBusy) { result.TrySetResult(false); return; }
                _orb?.ComeOver(); // walk over to the cursor before speaking up (the cursor companion is already there)
                try { result.TrySetResult(await voice.TryAnnounceAsync(text)); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { result.TrySetException(ex); }
            }))
            result.TrySetResult(false);
        return result.Task.WaitAsync(ct);
    }

    void IReminderDelivery.Show(string title, string text) => _dispatcher?.TryEnqueue(() => _tray?.ShowBalloon(title, text));

    private void StartTray()
    {
        var settings = _services!.GetRequiredService<ISettingsStore>();
        var autoStart = _services!.GetRequiredService<IAutoStart>();
        _tray = new TrayIcon(_orb!.Handle, Path.Combine(AppContext.BaseDirectory, "Assets", "glint.ico"), "GLINT", ToggleMainWindow, () =>
        [
            new("Open GLINT", () => ShowMainWindow()),
            new("What GLINT knows", () => { ShowMainWindow(); _main?.OpenMemory(); }),
            new("Settings", () => ShowMainWindow(openSettings: true)),
            null,
            new("Show GLINT on screen", () => _ = settings.SaveAsync(settings.Current with { ShowOrb = !settings.Current.ShowOrb }), () => settings.Current.ShowOrb),
            new("Start with Windows", () => autoStart.SetEnabled(!autoStart.IsEnabled), () => autoStart.IsEnabled),
            null,
            new("Quit GLINT", Quit)
        ]);
    }

    private void StartVoice()
    {
        var services = _services!;
        var voice = services.GetRequiredService<VoiceAssistant>();
        var pushToTalk = new PushToTalk(_orb!.Handle, voice, _dispatcher!, services.GetRequiredService<ILogger<PushToTalk>>());
        _stopVoice = pushToTalk.Dispose;
        var settings = services.GetRequiredService<ISettingsStore>();
        var tts = services.GetRequiredService<ITextToSpeech>();
        void BindKeys(GlintSettings s)
        {
            if (!Hotkey.TryParse(s.TalkHotkey, out var talk) || !Hotkey.TryParse(s.SelectionHotkey, out var selection)) return;
            if (pushToTalk.Bind(talk, selection) is not [var taken, ..]) return;
            // Voice-first: say it, since there may be no window open to show it in.
            _ = tts.SpeakAsync($"Another app is already using {taken} for something. Pick a different key in my settings.")
                .ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        }
        BindKeys(settings.Current);
        settings.Changed += (_, s) => _dispatcher!.TryEnqueue(() => BindKeys(s));
        services.GetRequiredService<IMicrophone>().LevelChanged += (_, level) =>
        {
            _orb.ShowMicLevel(level);
            _dispatcher!.TryEnqueue(() => _companion?.ShowMicLevel(level));
        };

        // Point & guide: draw where GLINT points (and the cursor companion flies there); a new question clears them.
        var overlay = new PointerOverlay(_dispatcher!, NativeMethods.ScaleFor(_orb.Handle));
        voice.PointRequested += (_, points) => _dispatcher!.TryEnqueue(() =>
        {
            overlay.Show(points);
            _companion?.PointAt(points);
        });
        pushToTalk.Pressed += (_, _) =>
        {
            overlay.Clear();
            _companion?.StopPointing();
        };
        _stopVoice = () => { pushToTalk.Dispose(); overlay.Destroy(); _companion?.Destroy(); };

        // Voice turns land in the normal history; keep the sidebar (and an open chat) in sync.
        var shell = services.GetRequiredService<ShellViewModel>();
        voice.ConversationUpdated += async (_, id) =>
        {
            await shell.RefreshAsync();
            if (shell.Chat.ConversationId == id && !shell.Chat.IsBusy) await shell.Chat.LoadAsync(id);
        };

        // Fetch/load the speech model in the background so the first question doesn't wait for it.
        var speech = services.GetRequiredService<ISpeechToText>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<App>();
        _ = Task.Run(async () =>
        {
            try { await speech.WarmUpAsync(); }
            catch (VoiceUnavailableException ex) { LogVoiceWarmUpFailed(logger, ex); }
        });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Speech model warm-up failed; will retry on first use")]
    private static partial void LogVoiceWarmUpFailed(ILogger logger, Exception ex);

    /// <summary>True when GLINT stays reachable with its main window closed (tray icon, orb or cursor companion).</summary>
    public bool CanRunInBackground => _tray?.IsVisible == true || _orb?.AppWindow.IsVisible == true || _showsCompanion;

    private bool _showsCompanion;

    /// <summary>Shows GLINT the way the settings say: the sparkle beside the pointer, the orb, or neither.</summary>
    private void ApplyPresence(GlintSettings s)
    {
        _showsCompanion = s.ShowOrb && s.Companion == CompanionStyle.Cursor;
        if (_showsCompanion) _companion?.Show(); else _companion?.Hide();
        SetOrbVisible(s.ShowOrb && s.Companion == CompanionStyle.Orb);
    }

    /// <summary>Called when the main window is closed to the background; explains it once per session.</summary>
    public void OnMainWindowHidden()
    {
        if (_toldAboutTray || _tray is not { IsVisible: true } tray) return;
        _toldAboutTray = true;
        var talk = _services?.GetRequiredService<ISettingsStore>().Current.TalkHotkey ?? Hotkey.Default;
        tray.ShowBalloon("GLINT is still here", $"Hold {talk} to talk. Right-click this icon to quit.");
    }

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
        _stopReminders?.Invoke();
        _stopVoice?.Invoke();
        _tray?.Remove();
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
        if (_services?.GetService<ILoggerFactory>()?.CreateLogger<App>() is { } logger) LogUnhandled(logger, e.Exception);
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled UI exception")]
    private static partial void LogUnhandled(ILogger logger, Exception ex);
}
