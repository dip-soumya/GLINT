using GLINT.Presentation.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace GLINT.App.Views;

public sealed partial class ChatView : UserControl
{
    private const double StickThreshold = 48;
    private bool _stickToBottom = true;

    public ChatView(ChatViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        // A newly sent message always snaps the view to the latest turn.
        ViewModel.Messages.CollectionChanged += (_, _) => _stickToBottom = true;
        Loaded += (_, _) => FocusComposer();
    }

    public ChatViewModel ViewModel { get; }

    public void FocusComposer() => Composer.Focus(FocusState.Programmatic);

    private void Composer_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && ViewModel.IsBusy)
        {
            ViewModel.StopCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key != VirtualKey.Enter) return;
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        if (shift) return; // newline
        e.Handled = true;
        if (ViewModel.SendCommand.CanExecute(null)) ViewModel.SendCommand.Execute(null);
    }

    private void Suggestion_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Draft = (string)((FrameworkElement)sender).Tag;
        FocusComposer();
        Composer.SelectionStart = ViewModel.Draft.Length;
    }

    private void Scroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) =>
        _stickToBottom = Scroller.ScrollableHeight - Scroller.VerticalOffset <= StickThreshold;

    // Streaming grows the timeline; follow it only if the user hasn't scrolled up to read.
    private void Timeline_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_stickToBottom) Scroller.ChangeView(null, Scroller.ScrollableHeight, null, disableAnimation: true);
    }

    private void CopyMessage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MessageViewModel m) ClipboardHelper.CopyText(m.Text);
    }

    private void Error_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ErrorMessage = null;
}
