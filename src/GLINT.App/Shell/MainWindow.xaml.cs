using System.Collections.ObjectModel;
using GLINT.App.Views;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Presentation.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GLINT.App.Shell;

public sealed partial class MainWindow : Window
{
    private readonly ChatView _chat;
    private readonly SettingsView _settings;
    private readonly MemoryView _memory;

    private readonly ObservableCollection<ConversationSummary> _shown = [];
    private readonly ISettingsStore _store;

    public MainWindow(ShellViewModel viewModel, SettingsViewModel settings, MemoryViewModel memory, ISettingsStore store)
    {
        ViewModel = viewModel;
        _store = store;
        InitializeComponent();

        _chat = new ChatView(viewModel.Chat);
        _settings = new SettingsView(settings);
        _memory = new MemoryView(memory);
        ChatHost.Content = _chat;
        SettingsHost.Content = _settings;
        MemoryHost.Content = _memory;
        ConversationList.ItemsSource = _shown;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarRegion);
        SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt };
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "glint.ico"));
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        SizeAndCenter();

        ViewModel.Conversations.CollectionChanged += (_, _) => Refilter();
        Activated += (_, e) => IsForeground = e.WindowActivationState != WindowActivationState.Deactivated;
        AppWindow.Closing += OnClosing;
        AuroraCanvas.SizeChanged += (_, e) =>
        {
            // One glow up and to the right, one down and to the left; they drift from there.
            Canvas.SetLeft(BlueGlow, e.NewSize.Width - BlueGlow.Width * 0.7);
            Canvas.SetTop(BlueGlow, -BlueGlow.Height * 0.35);
            Canvas.SetLeft(VioletGlow, -VioletGlow.Width * 0.35);
            Canvas.SetTop(VioletGlow, e.NewSize.Height - VioletGlow.Height * 0.55);
        };
        store.Changed += (_, s) => DispatcherQueue.TryEnqueue(() => ShowIdentity(s));
        ShowIdentity(store.Current);
        HighlightNav(null);
        RootGrid.Loaded += async (_, _) =>
        {
            AuroraDrift.Begin();
            await ViewModel.RefreshAsync();
            Refilter();
        };
    }

    /// <summary>The profile card, the greeting and the status chips follow the settings.</summary>
    private void ShowIdentity(GlintSettings s)
    {
        var name = s.UserName ?? "You";
        ProfileName.Text = name;
        AvatarInitial.Text = name[..1].ToUpperInvariant();
        ProfileStatus.Text = $"Hold {s.TalkHotkey} to talk";
        ModelChip.Text = s.Model.Replace("gemini-", "Gemini ", StringComparison.OrdinalIgnoreCase).Replace("-latest", "", StringComparison.OrdinalIgnoreCase);
        VoiceChip.Text = s.GlintVoice ? $"Voice · {GlintSettings.Voices.FirstOrDefault(v => v.Name == s.VoiceName).Label?.Split(':')[0] ?? "Heart"}" : "Windows voice";
        _chat.SetIdentity(s.UserName, s.TalkHotkey);
    }

    /// <summary>The sidebar list, narrowed by the search box.</summary>
    private void Refilter()
    {
        var query = SearchBox.Text.Trim();
        var match = ViewModel.Conversations.Where(c => query.Length == 0 || c.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!match.SequenceEqual(_shown))
        {
            _shown.Clear();
            foreach (var c in match) _shown.Add(c);
        }
        if (ViewModel.SelectedConversation is { } selected && _shown.Contains(selected)) ConversationList.SelectedItem = selected;
        EmptyHistory.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHistoryText.Text = ViewModel.Conversations.Count == 0 ? "Your conversations will appear here." : "No chats match that.";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Refilter();

    /// <summary>Marks the page you're on in the sidebar footer.</summary>
    private void HighlightNav(Button? active)
    {
        foreach (var nav in (Button[])[MemoryNav, SettingsNav])
            nav.Background = nav == active ? (Brush)Application.Current.Resources["GlintAccentTintBrush"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    public ShellViewModel ViewModel { get; }
    public bool IsForeground { get; private set; }

    public void BringToFront()
    {
        AppWindow.Show();
        Activate();
    }

    public void OpenSettings()
    {
        Show(SettingsHost);
        HighlightNav(SettingsNav);
        _ = _settings.OnShownAsync();
    }

    public void OpenMemory()
    {
        Show(MemoryHost);
        HighlightNav(MemoryNav);
        _ = _memory.OnShownAsync();
    }

    private void ShowChat()
    {
        Show(ChatHost);
        HighlightNav(null);
        _chat.FocusComposer();
    }

    private void Show(ContentControl pane)
    {
        foreach (var p in (ContentControl[])[ChatHost, SettingsHost, MemoryHost])
            p.Visibility = p == pane ? Visibility.Visible : Visibility.Collapsed;
        if (pane != ChatHost) ConversationList.SelectedItem = null;
    }

    private void Memory_Click(object sender, RoutedEventArgs e) => OpenMemory();

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.NewChatCommand.Execute(null);
        ShowChat();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void ConversationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConversationList.SelectedItem is not ConversationSummary selected) return;
        ViewModel.SelectedConversation = selected;
        ShowChat();
    }

    private async void DeleteConversation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ConversationSummary c)
            await ViewModel.DeleteCommand.ExecuteAsync(c);
    }

    private async void RenameConversation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ConversationSummary c) return;
        var input = new TextBox { Text = c.Title, MaxLength = ShellViewModel.MaxTitleLength, SelectionStart = 0, SelectionLength = c.Title.Length };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Rename conversation",
            Content = input,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.RenameAsync(c, input.Text);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (App.Current.IsExiting) return;
        e.Cancel = true;
        // Closing just tucks the window away; GLINT keeps running in the tray / orb (reminders need it alive).
        if (App.Current.CanRunInBackground)
        {
            sender.Hide();
            App.Current.OnMainWindowHidden();
        }
        else App.Current.Quit();
    }

    private void SizeAndCenter()
    {
        var scale = NativeMethods.ScaleFor(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        int w = (int)(1180 * scale), h = (int)(780 * scale);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        w = Math.Min(w, work.Width); h = Math.Min(h, work.Height);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(720 * scale);
            p.PreferredMinimumHeight = (int)(520 * scale);
        }
    }
}
