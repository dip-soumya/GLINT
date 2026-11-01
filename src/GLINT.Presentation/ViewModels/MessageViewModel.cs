using CommunityToolkit.Mvvm.ComponentModel;
using GLINT.Core.AI;

namespace GLINT.Presentation.ViewModels;

public sealed partial class MessageViewModel(ChatRole role, string text, DateTimeOffset timestamp) : ObservableObject
{
    public ChatRole Role { get; } = role;
    public bool IsUser => Role == ChatRole.User;
    public DateTimeOffset Timestamp { get; } = timestamp;

    [ObservableProperty] public partial string Text { get; set; } = text;
    [ObservableProperty] public partial bool IsStreaming { get; set; }
    /// <summary>Reply was stopped or failed midway; the UI marks it as incomplete.</summary>
    [ObservableProperty] public partial bool IsInterrupted { get; set; }
}
