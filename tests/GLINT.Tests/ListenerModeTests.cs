using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class ListenerModeTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new();
    private readonly RecordingMemory _memory = new();
    private readonly IConversationStore _store;
    private readonly FakeSettingsStore _settings = new();
    private readonly ConversationService _sut;

    public ListenerModeTests()
    {
        _store = Db.Store(_dir);
        _sut = new ConversationService(_model, _store, _settings, new AssistantActivity(), _memory, TimeProvider.System, NullLogger<ConversationService>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    private async Task SayAsync(Guid id, string text) => await _sut.StreamReplyAsync(id, text, Ct).ToListAsync(Ct);

    [Theory]
    [InlineData("ugh I just need to vent rn", true)]
    [InlineData("can i just vent for a sec", true)]
    [InlineData("i really really need to rant", true)]
    [InlineData("lemme vent", true)]
    [InlineData("turn on listener mode", true)]
    [InlineData("the air vent is noisy", false)]
    [InlineData("he went on a rant in the meeting", false)]
    [InlineData("can I rant for a sec", true)]
    [InlineData("Can you just listen?", true)]
    [InlineData("I don’t need advice, I need someone to talk to", true)]
    [InlineData("what's a good name for an event handler", false)]
    public void Recognises_requests_to_be_heard(string text, bool expected) => Assert.Equal(expected, ListenerMode.IsStartRequest(text));

    [Fact]
    public async Task Venting_gets_a_neutral_title_listener_prompt_and_a_privacy_note_without_a_local_model()
    {
        var c = await _sut.CreateConversationAsync("I need to vent about my manager", Ct);
        Assert.Equal(ListenerMode.PrivateTitle, c.Title);

        await SayAsync(c.Id, "I need to vent about my manager");
        Assert.True(await _store.IsPrivateAsync(c.Id, Ct));
        Assert.Contains("LISTENER MODE", _model.LastRequest!.SystemInstruction, StringComparison.Ordinal);
        Assert.Contains("install Ollama", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);

        await SayAsync(c.Id, "he took credit for my work again");
        Assert.Contains("LISTENER MODE", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);
        Assert.DoesNotContain("install Ollama", _model.LastRequest.SystemInstruction, StringComparison.Ordinal); // said once

        await SayAsync(c.Id, "ok i'm done venting, thanks");
        Assert.False(await _store.IsPrivateAsync(c.Id, Ct));
        Assert.DoesNotContain("LISTENER MODE", _model.LastRequest.SystemInstruction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_a_local_model_venting_and_its_learning_stay_on_the_local_model()
    {
        await _settings.SaveAsync(new GlintSettings { LocalModel = "gemma3:4b" }, Ct);
        var c = await _sut.CreateConversationAsync("hi", Ct);
        await SayAsync(c.Id, "hi");
        Assert.Equal(GlintSettings.DefaultModel, _model.LastRequest!.Model);

        await SayAsync(c.Id, "can I rant for a sec");
        Assert.Equal("local:gemma3:4b", _model.LastRequest.Model);
        Assert.Equal("local:gemma3:4b", _memory.LastModel);
    }

    private sealed class RecordingMemory : IPersonalMemory
    {
        public string? LastModel { get; private set; }
        public Task<string?> BuildContextAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public void Learn(string userText, string? model = null) => LastModel = model;
    }
}
