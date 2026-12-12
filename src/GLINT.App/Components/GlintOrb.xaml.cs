using GLINT.Core.Assistant;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GLINT.App.Components;

/// <summary>GLINT's visual identity. Purely presentational: callers push an <see cref="AssistantState"/>.</summary>
public sealed partial class GlintOrb : UserControl
{
    private double _level;
    private AssistantState _state;

    public GlintOrb()
    {
        InitializeComponent();
        Loaded += (_, _) => SetState(AssistantState.Idle, animate: false);
    }

    public void SetState(AssistantState state, bool animate = true)
    {
        _state = state;
        if (state != AssistantState.Idle) Root.Opacity = 1.0; // perk up when addressed or speaking
        if (state != AssistantState.Listening) SetLevel(0, smooth: false);
        VisualStateManager.GoToState(this, state.ToString(), animate);
    }

    /// <summary>Focus timer ring: the fraction of the session left (1 = just started), or null to hide it.</summary>
    public void SetFocus(double? remaining)
    {
        if (remaining is not { } r || ActualWidth <= 0)
        {
            FocusArc.Visibility = Visibility.Collapsed;
            return;
        }
        const double inset = 3;
        double radius = ActualWidth / 2 - inset, cx = ActualWidth / 2, cy = ActualHeight / 2;
        r = Math.Clamp(r, 0.002, 1);
        if (r >= 0.999)
            FocusArc.Data = new EllipseGeometry { Center = new Windows.Foundation.Point(cx, cy), RadiusX = radius, RadiusY = radius };
        else
        {
            var angle = r * 2 * Math.PI; // clockwise from 12 o'clock
            var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(cx, cy - radius), IsClosed = false };
            figure.Segments.Add(new ArcSegment
            {
                Point = new Windows.Foundation.Point(cx + radius * Math.Sin(angle), cy - radius * Math.Cos(angle)),
                Size = new Windows.Foundation.Size(radius, radius),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = r > 0.5
            });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            FocusArc.Data = geometry;
        }
        FocusArc.Visibility = Visibility.Visible;
    }

    /// <summary>Dims the orb while nobody's around (or late at night); it wakes as soon as anything happens.</summary>
    public void SetDozing(bool dozing) => Root.Opacity = dozing && _state is AssistantState.Idle ? 0.4 : 1.0;

    /// <summary>Swells the core with your voice (0–1), so you can see GLINT hearing you.</summary>
    public void SetLevel(double level, bool smooth = true)
    {
        if (smooth && _state != AssistantState.Listening) return; // late samples after recording stopped
        // Rise fast, fall slowly: reads as speech rather than flicker.
        _level = !smooth ? level : level > _level ? level : _level * 0.8 + level * 0.2;
        Voice.ScaleX = Voice.ScaleY = 1 + 0.22 * Math.Clamp(_level, 0, 1);
    }
}
