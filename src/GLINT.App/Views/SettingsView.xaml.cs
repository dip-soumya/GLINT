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

    public async Task OnShownAsync()
    {
        await ViewModel.LoadAsync();
        // An editable combo box doesn't draw text it was given before it loaded; selecting the item does.
        Select(ModelBox, ViewModel.Model);
        Select(ActionModelBox, ViewModel.ActionModel);
    }

    private void Select(ComboBox box, string value)
    {
        if (value.Length > 0 && ViewModel.AvailableModels.Contains(value)) box.SelectedItem = value;
    }
}
