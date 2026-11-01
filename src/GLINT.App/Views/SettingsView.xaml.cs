using GLINT.Presentation.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace GLINT.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }

    public Task OnShownAsync() => ViewModel.LoadAsync();
}
