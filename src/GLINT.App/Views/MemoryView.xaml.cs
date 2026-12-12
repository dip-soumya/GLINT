using GLINT.Core.Memory;
using GLINT.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GLINT.App.Views;

public sealed partial class MemoryView : UserControl
{
    public MemoryView(MemoryViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        // Memories learned from conversations arrive on a background thread.
        ViewModel.ExternalChange += (_, _) => DispatcherQueue.TryEnqueue(async () =>
        {
            if (Visibility == Visibility.Visible) await ViewModel.LoadAsync();
        });
    }

    public MemoryViewModel ViewModel { get; }

    public Task OnShownAsync() => ViewModel.LoadAsync();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MemoryItem item) await ViewModel.DeleteCommand.ExecuteAsync(item);
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MemoryItem item) return;
        var f = MemoryViewModel.FieldsOf(item);
        TextBox Box(string header, string text, string placeholder = "") => new() { Header = header, Text = text, PlaceholderText = placeholder };
        var title = Box(item.Kind == MemoryKind.Person ? "Name" : "Title", f.Title);
        var detail = Box("Notes", f.Detail);
        detail.AcceptsReturn = true;
        detail.TextWrapping = TextWrapping.Wrap;
        var relationship = Box("Relationship", f.Relationship, "friend, mom, manager…");
        var birthday = Box("Birthday (month-day)", f.Birthday, "03-04");
        var anniversary = Box("Anniversary (month-day)", f.Anniversary, "12-12");
        var date = Box("Date", f.Date, "2026-11-06");
        var time = Box("Time (24-hour, optional)", f.Time, "11:00");
        var category = Box("Category", f.Category, "project, goal, preference…");
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };

        var fields = new StackPanel { Spacing = 10, MinWidth = 380 };
        fields.Children.Add(title);
        switch (item.Kind)
        {
            case MemoryKind.Person:
                foreach (var b in (TextBox[])[relationship, birthday, anniversary]) fields.Children.Add(b);
                break;
            case MemoryKind.Event:
                fields.Children.Add(date);
                fields.Children.Add(time);
                break;
            default:
                fields.Children.Add(category);
                break;
        }
        fields.Children.Add(detail);
        fields.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Edit memory",
            Content = new ScrollViewer { Content = fields },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var message = await ViewModel.SaveEditAsync(item, new MemoryViewModel.EditFields(title.Text, detail.Text, relationship.Text,
                    birthday.Text, anniversary.Text, date.Text, time.Text, category.Text));
                if (message is not null)
                {
                    (error.Message, error.IsOpen, args.Cancel) = (message, true, true); // keep the dialog open to fix it
                }
            }
            finally { deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }

    private void Draft_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !ViewModel.TeachCommand.CanExecute(null)) return;
        e.Handled = true;
        ViewModel.TeachCommand.Execute(null);
    }
}
