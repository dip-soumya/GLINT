using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GLINT.Core.AI;
using System.Windows.Input;
using GLINT.Core.Agent;
using GLINT.Core.Conversations;

namespace GLINT.Presentation.ViewModels;

/// <summary>
/// One conversation's timeline. Must be driven from the UI thread: awaits deliberately resume on the
/// captured context so collection/property updates happen where WinUI expects them.
/// </summary>
/// <summary>A dropped file waiting to go with the next message: either a blob the model reads (image, PDF) or text.</summary>
public sealed record ChatAttachment(string Name, ImagePart? Blob, string? Text);

public sealed partial class ChatViewModel : ObservableObject
{
    internal const int LoadLimit = 200;
    private readonly ConversationService _conversations;
    private readonly IConversationStore _store;
    private readonly TimeProvider _time;
    private readonly Opener? _opener;

    public ChatViewModel(ConversationService conversations, IConversationStore store, TimeProvider time, Opener? opener = null)
    {
        (_conversations, _store, _time, _opener) = (conversations, store, time, opener);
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

    public ObservableCollection<ChatAttachment> Attachments { get; } = [];
    public bool HasAttachments => Attachments.Count > 0;

    internal const long MaxAttachmentBytes = 15 * 1024 * 1024;
    internal const int MaxTextAttachmentChars = 60_000;

    private static readonly Dictionary<string, string> BlobTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
        [".gif"] = "image/gif", [".pdf"] = "application/pdf"
    };

    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml", ".log", ".ini", ".toml", ".sql", ".html", ".css",
        ".cs", ".xaml", ".csproj", ".py", ".js", ".ts", ".tsx", ".jsx", ".java", ".kt", ".c", ".h", ".cpp", ".hpp", ".go", ".rs", ".rb", ".php", ".sh", ".ps1"
    };

    /// <summary>Adds a dropped file. Returns a message to show when it can't be used, otherwise null.</summary>
    public string? AddAttachment(string name, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(data);
        if (data.LongLength > MaxAttachmentBytes) return $"{name} is too big (max 15 MB).";
        var ext = Path.GetExtension(name);
        ChatAttachment? a = BlobTypes.TryGetValue(ext, out var mime) ? new ChatAttachment(name, new ImagePart(data, mime), null)
            : TextTypes.Contains(ext) ? new ChatAttachment(name, null, Truncate(System.Text.Encoding.UTF8.GetString(data)))
            : null;
        if (a is null) return $"GLINT can't read {ext} files yet. Images, PDFs, and text or code files work.";
        Attachments.Add(a);
        OnPropertyChanged(nameof(HasAttachments));
        SendCommand.NotifyCanExecuteChanged();
        return null;

        static string Truncate(string s) => s.Length <= MaxTextAttachmentChars ? s : s[..MaxTextAttachmentChars] + "\n…(truncated)";
    }

    [RelayCommand]
    private void RemoveAttachment(ChatAttachment? a)
    {
        if (a is null || !Attachments.Remove(a)) return;
        OnPropertyChanged(nameof(HasAttachments));
        SendCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The message as sent: typed text, text files inline, and a note of what was attached so history shows it.</summary>
    internal static string Compose(string draft, IReadOnlyList<ChatAttachment> attachments)
    {
        var text = new System.Text.StringBuilder(draft.Trim().Length > 0 ? draft.Trim() : "Take a look at this.");
        foreach (var a in attachments.Where(a => a.Text is not null))
            text.Append("\n\nAttached file ").Append(a.Name).Append(":\n```\n").Append(a.Text).Append("\n```");
        var blobs = attachments.Where(a => a.Blob is not null).Select(a => a.Name).ToList();
        if (blobs.Count > 0) text.Append("\n\n(attached: ").Append(string.Join(", ", blobs)).Append(')');
        return text.ToString();
    }

    private bool CanSend() => !IsBusy && (!string.IsNullOrWhiteSpace(Draft) || Attachments.Count > 0)
        && Draft.Length <= ConversationService.MaxUserMessageLength;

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
            // Pointer markers from voice replies were drawn on screen at the time; they aren't text to show.
            Messages.Add(new MessageViewModel(m.Role, GLINT.Core.Voice.PointMarkers.Strip(m.Text), m.CreatedAt) { IsInterrupted = m.Status == MessageStatus.Interrupted });
    }

    private async Task SendAsync(CancellationToken ct)
    {
        var attachments = Attachments.ToList();
        var text = Compose(Draft, attachments);
        var options = new ReplyOptions([.. attachments.Where(a => a.Blob is not null).Select(a => a.Blob!)], CanOpen: _opener?.Enabled == true,
            Apps: _opener?.Enabled == true ? await _opener.InstalledAppsAsync(ct) : null);
        Attachments.Clear();
        OnPropertyChanged(nameof(HasAttachments));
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

            await foreach (var delta in _conversations.StreamReplyAsync(ConversationId.Value, text, options, ct))
                reply.Text += delta;
            var full = reply.Text;
            reply.Text = GLINT.Core.Voice.PointMarkers.Strip(full);
            if (_opener is not null && await _opener.OpenAsync(full, text, ct) is { } opened)
            {
                reply.Text += "\n\n" + opened.Note;
                await _conversations.AppendNoteAsync(ConversationId.Value, opened.Note, ct);
            }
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
