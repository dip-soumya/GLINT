using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GLINT.App.Components;

/// <summary>
/// One setting as a card: icon, title, a line of explanation, and its control on the right, or underneath when
/// <see cref="Stacked"/> (for wide inputs like a key or a list). Its look lives in Themes/Glint.xaml.
/// </summary>
public sealed partial class SettingCard : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingCard), new PropertyMetadata(""));
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingCard), new PropertyMetadata("", (d, _) => ((SettingCard)d).Arrange()));
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SettingCard), new PropertyMetadata(""));
    public static readonly DependencyProperty StackedProperty =
        DependencyProperty.Register(nameof(Stacked), typeof(bool), typeof(SettingCard), new PropertyMetadata(false, (d, _) => ((SettingCard)d).Arrange()));

    private FrameworkElement? _content, _description;

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public bool Stacked { get => (bool)GetValue(StackedProperty); set => SetValue(StackedProperty, value); }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _content = GetTemplateChild("PART_Content") as FrameworkElement;
        _description = GetTemplateChild("PART_Description") as FrameworkElement;
        Arrange();
    }

    private void Arrange()
    {
        if (_description is not null) _description.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
        if (_content is null) return;
        Grid.SetRow(_content, Stacked ? 1 : 0);
        Grid.SetColumn(_content, Stacked ? 1 : 2);
        Grid.SetColumnSpan(_content, Stacked ? 2 : 1);
        _content.HorizontalAlignment = Stacked ? HorizontalAlignment.Stretch : HorizontalContentAlignment;
    }
}
