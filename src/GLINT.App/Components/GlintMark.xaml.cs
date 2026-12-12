using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GLINT.App.Components;

/// <summary>GLINT's sparkle mark. <see cref="Animated"/> makes it twinkle (the home screen); otherwise it sits still.</summary>
public sealed partial class GlintMark : UserControl
{
    public static readonly DependencyProperty AnimatedProperty =
        DependencyProperty.Register(nameof(Animated), typeof(bool), typeof(GlintMark), new PropertyMetadata(false, (d, _) => ((GlintMark)d).Sync()));
    public static readonly DependencyProperty ShowGlowProperty =
        DependencyProperty.Register(nameof(ShowGlow), typeof(bool), typeof(GlintMark), new PropertyMetadata(true, (d, _) => ((GlintMark)d).Sync()));

    public GlintMark()
    {
        InitializeComponent();
        Loaded += (_, _) => Sync();
        Unloaded += (_, _) => Twinkle.Stop();
        // The glow spreads well past the star, like light does.
        SizeChanged += (_, e) => Glow.Margin = new Thickness(-e.NewSize.Width * 0.4);
    }

    public bool Animated { get => (bool)GetValue(AnimatedProperty); set => SetValue(AnimatedProperty, value); }
    public bool ShowGlow { get => (bool)GetValue(ShowGlowProperty); set => SetValue(ShowGlowProperty, value); }

    private void Sync()
    {
        Glow.Visibility = ShowGlow ? Visibility.Visible : Visibility.Collapsed;
        if (Animated && IsLoaded) Twinkle.Begin();
        else Twinkle.Stop();
    }
}
