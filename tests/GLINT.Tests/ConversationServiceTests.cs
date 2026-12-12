using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class ConversationServiceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new();
    private readonly AssistantActivity _activity = new();
    private readonly IConversationStore _store;
    private readonly ConversationService _sut;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ConversationServiceTests()
    {
        _store = Db.Store(_dir);
        _sut = new ConversationService(_model, _store, new FakeSettingsStore(), _activity, NoMemory.Instance, TimeProvider.System, NullLogger<ConversationService>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    private async Task<(Guid Id, string Reply)> SendAsync(string text)
    {
        var c = await _sut.CreateConversationAsync(text, Ct);
        var reply = string.Concat(await _sut.StreamReplyAsync(c.Id, text, Ct).ToListAsync(Ct));
        return (c.Id, reply);
    }

    [Fact]
    public async Task Successful_reply_is_streamed_and_both_turns_persisted()
    {
        var (id, reply) = await SendAsync("  hi GLINT  ");

        Assert.Equal("Hello there", reply);
        var stored = await _store.GetMessagesAsync(id, 10, Ct);
        Assert.Collection(stored,
            m => Assert.Equal((ChatRole.User, "hi GLINT", MessageStatus.Complete), (m.Role, m.Text, m.Status)),
            m => Assert.Equal((ChatRole.Assistant, "Hello there", MessageStatus.Complete), (m.Role, m.Text, m.Status)));
        Assert.Equal(AssistantState.Completed, _activity.State);
        Assert.Contains("GLINT", _model.LastRequest!.SystemInstruction);
    }

    [Fact]
    public async Task Cancelled_reply_keeps_partial_text_as_interrupted()
    {
        _model.Handler = (_, ct) => FakeChatModel.Hang("partial", ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var c = await _sut.CreateConversationAsync("x", Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in _sut.StreamReplyAsync(c.Id, "x", cts.Token)) await cts.CancelAsync();
        });

        var last = (await _store.GetMessagesAsync(c.Id, 10, Ct))[^1];
        Assert.Equal((ChatRole.Assistant, "partial", MessageStatus.Interrupted), (last.Role, last.Text, last.Status));
        Assert.Equal(AssistantState.Idle, _activity.State);
    }

    [Fact]
    public async Task Provider_failure_propagates_and_sets_error_state()
    {
        _model.Handler = (_, _) => FakeChatModel.FailAfter("half", AiErrorKind.Unavailable);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => SendAsync("x"));

        Assert.Equal(AiErrorKind.Unavailable, ex.Kind);
        Assert.Equal(AssistantState.Error, _activity.State);
    }

    [Fact]
    public async Task Empty_safety_response_is_reported_as_blocked()
    {
        _model.Handler = (_, _) => new[] { new ChatStreamChunk(null, FinishReason.Safety) }.ToAsyncEnumerable();
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => SendAsync("x"));
        Assert.Equal(AiErrorKind.ContentBlocked, ex.Kind);
    }

    [Fact]
    public async Task Concurrent_replies_are_rejected()
    {
        _model.Handler = (_, ct) => FakeChatModel.Hang("a", ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var c = await _sut.CreateConversationAsync("x", Ct);
        await using var first = _sut.StreamReplyAsync(c.Id, "x", cts.Token).GetAsyncEnumerator(cts.Token);
        Assert.True(await first.MoveNextAsync());

        await Assert.ThrowsAsync<ConversationBusyException>(async () => await _sut.StreamReplyAsync(c.Id, "y", Ct).ToListAsync(Ct));
        await cts.CancelAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n ")]
    public async Task Blank_messages_are_rejected(string text)
        => await Assert.ThrowsAsync<ArgumentException>(async () => await _sut.StreamReplyAsync(Guid.NewGuid(), text, Ct).ToListAsync(Ct));

    [Fact]
    public void Oversized_message_is_rejected()
        => Assert.Throws<ArgumentException>(() => ConversationService.ValidateUserText(new string('a', ConversationService.MaxUserMessageLength + 1)));

    [Theory]
    [InlineData("Explain   recursion\nplease", "Explain recursion please")]
    [InlineData("", "New conversation")]
    [InlineData("This is a deliberately long first message that will be cut", "This is a deliberately long first message that…")]
    public void Title_is_whitespace_normalised_and_truncated(string input, string expected)
        => Assert.Equal(expected, ConversationService.DeriveTitle(input));

    [Fact]
    public void History_respects_budget_merges_roles_and_starts_with_user()
    {
        static StoredMessage M(ChatRole r, string t) => new(0, Guid.Empty, r, t, MessageStatus.Complete, default);
        var msgs = new[]
        {
            M(ChatRole.User, new string('x', 100)),   // dropped by budget
            M(ChatRole.Assistant, "a1"),              // dropped: history must start with user
            M(ChatRole.User, "u2"),
            M(ChatRole.User, "u3"),                   // merged with u2 (failed reply in between)
            M(ChatRole.Assistant, "a3"),
        };

        var h = ConversationService.BuildHistory(msgs, charBudget: 50);

        Assert.Equal(2, h.Count);
        Assert.Equal((ChatRole.User, "u2\n\nu3"), (h[0].Role, ((TextPart)h[0].Parts[0]).Text));
        Assert.Equal(ChatRole.Assistant, h[1].Role);
    }

    [Fact]
    public void History_always_keeps_latest_message_even_if_over_budget()
    {
        var big = new StoredMessage(0, Guid.Empty, ChatRole.User, new string('x', 500), MessageStatus.Complete, default);
        Assert.Single(ConversationService.BuildHistory([big], charBudget: 10));
    }
}
