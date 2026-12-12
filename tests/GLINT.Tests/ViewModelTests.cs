using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Presentation.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class ViewModelTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new();
    private readonly IConversationStore _store;
    private readonly ShellViewModel _shell;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ViewModelTests()
    {
        _store = Db.Store(_dir);
        var service = new ConversationService(_model, _store, new FakeSettingsStore(), new AssistantActivity(), NoMemory.Instance, TimeProvider.System, NullLogger<ConversationService>.Instance);
        _shell = new ShellViewModel(_store, new ChatViewModel(service, _store, TimeProvider.System));
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Dropped_files_go_with_the_message_pdfs_as_blobs_and_code_inline()
    {
        var chat = _shell.Chat;
        Assert.Null(chat.AddAttachment("notes.pdf", [1, 2, 3]));
        Assert.Null(chat.AddAttachment("Program.cs", "Console.WriteLine(1);"u8.ToArray()));
        Assert.NotNull(chat.AddAttachment("movie.mkv", [0]));
        Assert.True(chat.SendCommand.CanExecute(null)); // attachments alone are enough to send

        await chat.SendCommand.ExecuteAsync(null);

        var last = _model.LastRequest!.Messages[^1];
        var pdf = Assert.IsType<ImagePart>(last.Parts[0]);
        Assert.Equal("application/pdf", pdf.MimeType);
        var text = Assert.IsType<TextPart>(last.Parts[1]).Text;
        Assert.StartsWith("Take a look at this.", text, StringComparison.Ordinal);
        Assert.Contains("Attached file Program.cs:\n```\nConsole.WriteLine(1);\n```", text, StringComparison.Ordinal);
        Assert.Contains("(attached: notes.pdf)", text, StringComparison.Ordinal);
        Assert.Empty(chat.Attachments);
    }

    [Fact]
    public async Task Sending_creates_conversation_and_streams_reply()
    {
        var chat = _shell.Chat;
        Assert.False(chat.SendCommand.CanExecute(null));
        chat.Draft = "Hey";
        Assert.True(chat.SendCommand.CanExecute(null));

        await chat.SendCommand.ExecuteAsync(null);

        Assert.Equal("", chat.Draft);
        Assert.Equal(["Hey", "Hello there"], chat.Messages.Select(m => m.Text));
        Assert.False(chat.Messages[1].IsStreaming);
        Assert.Equal("Hey", _shell.Conversations.Single().Title);
        Assert.Equal(chat.ConversationId, _shell.SelectedConversation!.Id);
    }

    [Fact]
    public async Task Provider_error_shows_friendly_message_and_keeps_partial_reply()
    {
        _model.Handler = (_, _) => FakeChatModel.FailAfter("par", AiErrorKind.RateLimited);
        _shell.Chat.Draft = "x";
        await _shell.Chat.SendCommand.ExecuteAsync(null);

        Assert.Equal(new AiProviderException(AiErrorKind.RateLimited, "").UserMessage, _shell.Chat.ErrorMessage);
        Assert.True(_shell.Chat.Messages[^1].IsInterrupted);
        Assert.False(_shell.Chat.IsBusy);
    }

    [Fact]
    public async Task Stop_cancels_stream_and_marks_reply_interrupted()
    {
        _model.Handler = (_, ct) => FakeChatModel.Hang("partial", ct);
        _shell.Chat.Draft = "x";
        var run = _shell.Chat.SendCommand.ExecuteAsync(null);
        while (_shell.Chat.Messages.Count < 2 || _shell.Chat.Messages[^1].Text.Length == 0) await Task.Delay(5, Ct);

        _shell.Chat.StopCommand.Execute(null);
        await run;

        Assert.True(_shell.Chat.Messages[^1].IsInterrupted);
        Assert.Null(_shell.Chat.ErrorMessage);
    }

    [Fact]
    public async Task Selecting_history_loads_messages_and_new_chat_clears()
    {
        _shell.Chat.Draft = "first";
        await _shell.Chat.SendCommand.ExecuteAsync(null);
        var id = _shell.Chat.ConversationId!.Value;

        _shell.NewChatCommand.Execute(null);
        Assert.True(_shell.Chat.IsEmpty);
        Assert.Null(_shell.SelectedConversation);

        _shell.SelectedConversation = _shell.Conversations.Single(c => c.Id == id);
        while (_shell.Chat.Messages.Count < 2) await Task.Delay(5, Ct);
        Assert.Equal(id, _shell.Chat.ConversationId);

        await _shell.DeleteCommand.ExecuteAsync(_shell.Conversations[0]);
        Assert.Empty(_shell.Conversations);
        Assert.True(_shell.Chat.IsEmpty);
    }

    [Fact]
    public async Task Rename_normalises_title_updates_list_and_store()
    {
        _shell.Chat.Draft = "original";
        await _shell.Chat.SendCommand.ExecuteAsync(null);
        var c = _shell.Conversations.Single();

        Assert.False(await _shell.RenameAsync(c, "   "));
        Assert.True(await _shell.RenameAsync(c, "  My   study\nplan "));

        Assert.Equal("My study plan", _shell.Conversations.Single().Title);
        Assert.Equal("My study plan", _shell.SelectedConversation!.Title);
        Assert.Equal("My study plan", (await _store.ListAsync(10, Ct)).Single().Title);
    }

    [Fact]
    public async Task Settings_save_key_write_only_and_test_connection_lists_models()
    {
        var secrets = new MemorySecretStore();
        var settings = new FakeSettingsStore();
        var autoStart = new FakeAutoStart();
        var vm = new SettingsViewModel(settings, secrets, _model, autoStart);
        await vm.LoadAsync(Ct);
        Assert.False(vm.HasStoredKey);

        vm.ApiKeyInput = "key-123";
        vm.Model = "gemini-b";
        vm.StartWithWindows = true;
        vm.TalkHotkey = "alt + ctrl + t";
        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(autoStart.IsEnabled);
        Assert.Equal("Ctrl+Alt+T", settings.Current.TalkHotkey);
        Assert.Equal("key-123", await secrets.GetAsync(SecretNames.GeminiApiKey, Ct));
        Assert.Equal("", vm.ApiKeyInput);
        Assert.True(vm.HasStoredKey);
        Assert.Equal("gemini-b", settings.Current.Model);
        Assert.Equal(["gemini-a", "gemini-b"], vm.AvailableModels);
        Assert.False(vm.IsStatusError);
    }

    [Fact]
    public async Task Settings_reject_invalid_or_duplicate_keys()
    {
        var settings = new FakeSettingsStore();
        var vm = new SettingsViewModel(settings, new MemorySecretStore(), _model, new FakeAutoStart());
        await vm.LoadAsync(Ct);

        vm.SelectionHotkey = vm.TalkHotkey;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsStatusError);

        vm.SelectionHotkey = "X";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsStatusError);
        Assert.Equal(Hotkey.DefaultSelection, settings.Current.SelectionHotkey);
    }

    [Fact]
    public async Task GLINT_appears_beside_the_pointer_by_default_and_the_orb_can_be_chosen()
    {
        var settings = new FakeSettingsStore();
        Assert.Equal(CompanionStyle.Cursor, settings.Current.Companion);
        Assert.Equal(CompanionStyle.Cursor, (settings.Current with { Companion = (CompanionStyle)7 }).Normalize().Companion);

        var vm = new SettingsViewModel(settings, new MemorySecretStore(), _model, new FakeAutoStart());
        await vm.LoadAsync(Ct);
        Assert.Equal(0, vm.CompanionIndex);
        vm.CompanionIndex = 1;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(CompanionStyle.Orb, settings.Current.Companion);
    }

    private sealed class FakeAutoStart : IAutoStart
    {
        public bool IsEnabled { get; private set; }
        public void SetEnabled(bool enabled) => IsEnabled = enabled;
    }
}
