using GLINT.Presentation.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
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
        Loaded += (_, _) =>
        {
            FocusComposer();
            HomeIntro.Begin();
        };
    }

    public ChatViewModel ViewModel { get; }

    public void FocusComposer() => Composer.Focus(FocusState.Programmatic);

    /// <summary>"Good evening, Soumyadip." and the talk key drawn as keycaps.</summary>
    public void SetIdentity(string? name, string talkHotkey)
    {
        var hour = DateTime.Now.Hour;
        var part = hour < 5 ? "Up late" : hour < 12 ? "Good morning" : hour < 17 ? "Good afternoon" : "Good evening";
        Greeting.Text = name is { Length: > 0 } ? $"{part}, {name}." : $"{part}.";
        TalkKeys.ItemsSource = talkHotkey.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The home screen's cards ask straight away; there's nothing to edit in "today's weather".</summary>
    private void Action_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Draft = (string)((FrameworkElement)sender).Tag;
        if (ViewModel.SendCommand.CanExecute(null)) ViewModel.SendCommand.Execute(null);
    }

    private async void Attach_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Current.MainWindowHandle);
        if (await picker.PickSingleFileAsync() is not { } file) return;
        try
        {
            var bytes = (await FileIO.ReadBufferAsync(file)).ToArray();
            if (ViewModel.AddAttachment(file.Name, bytes) is { } problem) ViewModel.ErrorMessage = problem;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ViewModel.ErrorMessage = $"Couldn't read that file: {ex.Message}";
        }
        FocusComposer();
    }

    // The composer's edge takes on the aurora while you're typing in it.
    private void Composer_GotFocus(object sender, RoutedEventArgs e) => ComposerGlow.Opacity = 0.85;

    private void Composer_LostFocus(object sender, RoutedEventArgs e) => ComposerGlow.Opacity = 0;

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

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Attach to your message";
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            foreach (var item in await e.DataView.GetStorageItemsAsync())
            {
                if (item is not StorageFile file) continue;
                var bytes = (await FileIO.ReadBufferAsync(file)).ToArray();
                if (ViewModel.AddAttachment(file.Name, bytes) is { } problem) ViewModel.ErrorMessage = problem;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ViewModel.ErrorMessage = $"Couldn't read that file: {ex.Message}";
        }
        finally { deferral.Complete(); }
        FocusComposer();
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ChatAttachment a) ViewModel.RemoveAttachmentCommand.Execute(a);
    }
}
