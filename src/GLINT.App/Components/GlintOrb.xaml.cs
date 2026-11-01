using GLINT.Core.Assistant;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GLINT.App.Components;

/// <summary>GLINT's visual identity. Purely presentational: callers push an <see cref="AssistantState"/>.</summary>
public sealed partial class GlintOrb : UserControl
{
    public GlintOrb()
    {
        InitializeComponent();
        Loaded += (_, _) => SetState(AssistantState.Idle, animate: false);
    }

    public void SetState(AssistantState state, bool animate = true) =>
        VisualStateManager.GoToState(this, state.ToString(), animate);
}
