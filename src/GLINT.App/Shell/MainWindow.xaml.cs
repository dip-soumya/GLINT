using GLINT.App.Views;
using GLINT.Core.Conversations;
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

    public MainWindow(ShellViewModel viewModel, SettingsViewModel settings)
    {
        ViewModel = viewModel;
        InitializeComponent();

        _chat = new ChatView(viewModel.Chat);
        _settings = new SettingsView(settings);
        ChatHost.Content = _chat;
        SettingsHost.Content = _settings;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarRegion);
        SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt };
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "glint.ico"));
        SizeAndCenter();

        ViewModel.Conversations.CollectionChanged += (_, _) => UpdateEmptyHistory();
        Activated += (_, e) => IsForeground = e.WindowActivationState != WindowActivationState.Deactivated;
        AppWindow.Closing += OnClosing;
        RootGrid.Loaded += async (_, _) =>
        {
            await ViewModel.RefreshAsync();
            UpdateEmptyHistory();
        };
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
        ChatHost.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Visible;
        ConversationList.SelectedItem = null;
        _ = _settings.OnShownAsync();
    }

    private void ShowChat()
    {
        SettingsHost.Visibility = Visibility.Collapsed;
        ChatHost.Visibility = Visibility.Visible;
        _chat.FocusComposer();
    }

    private void UpdateEmptyHistory() =>
        EmptyHistoryText.Visibility = ViewModel.Conversations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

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
        // With the orb present, closing just tucks the window away; GLINT keeps running in the orb.
        if (App.Current.IsOrbVisible) sender.Hide();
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
