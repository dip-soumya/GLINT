using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GLINT.Core.AI;
using System.Windows.Input;
using GLINT.Core.Conversations;

namespace GLINT.Presentation.ViewModels;

/// <summary>
/// One conversation's timeline. Must be driven from the UI thread: awaits deliberately resume on the
/// captured context so collection/property updates happen where WinUI expects them.
/// </summary>
public sealed partial class ChatViewModel : ObservableObject
{
    internal const int LoadLimit = 200;
    private readonly ConversationService _conversations;
    private readonly IConversationStore _store;
    private readonly TimeProvider _time;

    public ChatViewModel(ConversationService conversations, IConversationStore store, TimeProvider time)
    {
        (_conversations, _store, _time) = (conversations, store, time);
        SendCommand = new AsyncRelayCommand(SendAsync, CanSend);
        StopCommand = SendCommand.CreateCancelCommand();
        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    public ObservableCollection<MessageViewModel> Messages { get; } = [];
    public IAsyncRelayCommand SendCommand { get; }
    public ICommand StopCommand { get; }

    public Guid? ConversationId { get; private set; }

    /// <summary>Raised after the first message creates a conversation, so the shell can list it.</summary>
    public event EventHandler<ConversationSummary>? ConversationCreated;
    /// <summary>Raised after every reply attempt, so the shell can re-sort by recency.</summary>
    public event EventHandler? ConversationUpdated;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Draft { get; set; } = "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty] public partial string? ErrorMessage { get; set; }

    public bool IsEmpty => Messages.Count == 0;

    private bool CanSend() => !IsBusy && !string.IsNullOrWhiteSpace(Draft) && Draft.Length <= ConversationService.MaxUserMessageLength;

    public void StartNew()
    {
        if (IsBusy) SendCommand.Cancel();
        ConversationId = null;
        Messages.Clear();
        ErrorMessage = null;
    }

    public async Task LoadAsync(Guid conversationId, CancellationToken ct = default)
    {
        if (IsBusy) SendCommand.Cancel();
        var stored = await _store.GetMessagesAsync(conversationId, LoadLimit, ct);
        ConversationId = conversationId;
        ErrorMessage = null;
        Messages.Clear();
        foreach (var m in stored)
            Messages.Add(new MessageViewModel(m.Role, m.Text, m.CreatedAt) { IsInterrupted = m.Status == MessageStatus.Interrupted });
    }

    private async Task SendAsync(CancellationToken ct)
    {
        var text = Draft.Trim();
        IsBusy = true;
        ErrorMessage = null;
        MessageViewModel? reply = null;
        try
        {
            if (ConversationId is null)
            {
                var created = await _conversations.CreateConversationAsync(text, ct);
                ConversationId = created.Id;
                ConversationCreated?.Invoke(this, created);
            }
            Draft = "";
            Messages.Add(new MessageViewModel(ChatRole.User, text, _time.GetLocalNow()));
                reply = new MessageViewModel(ChatRole.Assistant, "", _time.GetLocalNow()) { IsStreaming = true };
            Messages.Add(reply);

            await foreach (var delta in _conversations.StreamReplyAsync(ConversationId.Value, text, ct))
                reply.Text += delta;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (reply is not null) reply.IsInterrupted = true;
        }
        catch (AiProviderException ex)
        {
            ErrorMessage = ex.UserMessage;
            if (reply is not null) reply.IsInterrupted = true;
        }
        finally
        {
            if (reply is not null)
            {
                reply.IsStreaming = false;
                if (reply.Text.Length == 0) Messages.Remove(reply); // nothing arrived: don't leave an empty bubble
            }
            IsBusy = false;
            ConversationUpdated?.Invoke(this, EventArgs.Empty);
        }
    }
}
