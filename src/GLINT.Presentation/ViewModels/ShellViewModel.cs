using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GLINT.Core.Conversations;

namespace GLINT.Presentation.ViewModels;

/// <summary>Sidebar: conversation history, new chat, delete. Owns the active <see cref="ChatViewModel"/>.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    internal const int HistoryLimit = 100;
    private readonly IConversationStore _store;
    private bool _suppressSelectionLoad;

    public ShellViewModel(IConversationStore store, ChatViewModel chat)
    {
        _store = store;
        Chat = chat;
        Chat.ConversationCreated += (_, c) => { Conversations.Insert(0, c); Select(c); };
        Chat.ConversationUpdated += async (_, _) => await RefreshAsync();
    }

    public ChatViewModel Chat { get; }
    public ObservableCollection<ConversationSummary> Conversations { get; } = [];

    [ObservableProperty] public partial ConversationSummary? SelectedConversation { get; set; }

    async partial void OnSelectedConversationChanged(ConversationSummary? value)
    {
        if (_suppressSelectionLoad || value is null || value.Id == Chat.ConversationId) return;
        await Chat.LoadAsync(value.Id);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var list = await _store.ListAsync(HistoryLimit);
        var selectedId = SelectedConversation?.Id;
        _suppressSelectionLoad = true;
        try
        {
            Conversations.Clear();
            foreach (var c in list) Conversations.Add(c);
            SelectedConversation = selectedId is { } id ? list.FirstOrDefault(c => c.Id == id) : null;
        }
        finally { _suppressSelectionLoad = false; }
    }

    [RelayCommand]
    private void NewChat()
    {
        Chat.StartNew();
        Select(null);
    }

    [RelayCommand]
    private async Task DeleteAsync(ConversationSummary? conversation)
    {
        if (conversation is null) return;
        await _store.DeleteAsync(conversation.Id);
        Conversations.Remove(conversation);
        if (Chat.ConversationId == conversation.Id) NewChat();
    }

    public const int MaxTitleLength = 80;

    /// <summary>Renames a conversation. Returns false (no change) for blank titles.</summary>
    public async Task<bool> RenameAsync(ConversationSummary conversation, string? title)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        var clean = string.Join(' ', (title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length == 0) return false;
        if (clean.Length > MaxTitleLength) clean = clean[..MaxTitleLength];
        if (clean == conversation.Title) return true;

        await _store.RenameAsync(conversation.Id, clean);
        var renamed = conversation with { Title = clean };
        var index = Conversations.IndexOf(conversation);
        var wasSelected = SelectedConversation?.Id == conversation.Id;
        if (index >= 0) Conversations[index] = renamed;
        if (wasSelected) Select(renamed);
        return true;
    }

    private void Select(ConversationSummary? c)
    {
        _suppressSelectionLoad = true;
        try { SelectedConversation = c; } finally { _suppressSelectionLoad = false; }
    }
}
