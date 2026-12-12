using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Focus;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GLINT.Tests;

public sealed class FocusTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 14, 20, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("lock in until 6", "2026-11-03T18:00")]
    [InlineData("ok focus till 6:30 pm", "2026-11-03T18:30")]
    [InlineData("focus until 2", "2026-11-04T02:00")]          // 2 pm already passed → 2 am... the next "2"
    [InlineData("deep work for 90 minutes", "2026-11-03T15:50")]
    [InlineData("lock in for an hour", "2026-11-03T15:20")]
    [InlineData("focus for 1.5 hours", "2026-11-03T15:50")]
    [InlineData("pomodoro", "2026-11-03T14:45")]
    [InlineData("lock in until 18:15", "2026-11-03T18:15")]
    public void Parses_session_requests(string text, string expected)
    {
        Assert.True(FocusIntent.TryParseStart(text, Now, out var ends, out _));
        Assert.Equal(DateTimeOffset.Parse(expected + "Z", System.Globalization.CultureInfo.InvariantCulture), ends);
    }

    [Theory]
    [InlineData("I have work until 6")]
    [InlineData("I should focus more")]
    [InlineData("focus for 20 hours")]
    public void Ignores_things_that_are_not_session_requests(string text) => Assert.False(FocusIntent.TryParseStart(text, Now, out _, out _));

    [Fact]
    public void Picks_up_the_goal_and_stop_phrases()
    {
        Assert.True(FocusIntent.TryParseStart("lock in on the GLINT overlay until 6", Now, out _, out var goal));
        Assert.Equal("the glint overlay", goal);
        Assert.True(FocusIntent.IsStop("ok stop the focus session"));
        Assert.True(FocusIntent.IsStop("i'm done focusing"));
        Assert.False(FocusIntent.IsStop("stop the music"));
    }

    private readonly FakeTimeProvider _time = new(Now);
    private readonly Speaker _speaker = new();
    private readonly FakeForeground _fg = new();
    private readonly FakeSettingsStore _settings = new();
    private FocusService Service() => new(_speaker, _fg, _settings, _time, NullLogger<FocusService>.Instance);
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Drifting_for_two_minutes_gets_one_nudge_then_a_pause()
    {
        var sut = Service();
        sut.Start(Now.AddHours(1), "GLINT");
        _fg.Info = new ForegroundInfo("chrome", "lofi beats - YouTube - Google Chrome", false);
        for (var i = 0; i < 12; i++) { await sut.TickAsync(Ct); _time.Advance(TimeSpan.FromSeconds(15)); } // 3 minutes
        var nudge = Assert.Single(_speaker.Said);
        Assert.Contains("YouTube", nudge, StringComparison.Ordinal);

        _fg.Info = new ForegroundInfo("Code", "Program.cs - GLINT - Visual Studio Code", false);
        await sut.TickAsync(Ct);
        Assert.Single(_speaker.Said);
    }

    [Theory]
    [InlineData(LockInTone.Gentle, "Hey, you're in a focus session until 3:20 PM. Want to get back to GLINT?")]
    [InlineData(LockInTone.NoFilter, "YouTube? Seriously? Lock tf in. You've got until 3:20 PM.")]
    public void Nudges_follow_the_chosen_tone(LockInTone tone, string expected)
        => Assert.Equal(expected, FocusService.Nudge(tone, "YouTube", new FocusSession(Now, Now.AddHours(1), "GLINT"), 0));

    [Fact]
    public async Task Session_end_is_celebrated_once_and_clears_the_timer()
    {
        var sut = Service();
        FocusSession? last = new(Now, Now, null);
        sut.Changed += (_, s) => last = s;
        sut.Start(Now.AddMinutes(90), null);
        _time.Advance(TimeSpan.FromMinutes(91));
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);
        Assert.Equal(["Focus session done! You locked in for 1 hour 30 minutes. Take a proper break, you earned it."], _speaker.Said);
        Assert.Null(last);
        Assert.Null(sut.Current);
    }

    [Fact]
    public async Task Saying_lock_in_starts_a_session_and_tells_the_model()
    {
        var focus = Service();
        var model = new FakeChatModel();
        var service = new ConversationService(model, Db.Store(_dir), _settings, new AssistantActivity(), NoMemory.Instance, _time,
            NullLogger<ConversationService>.Instance, focus);
        var c = await service.CreateConversationAsync("x", Ct);
        await service.StreamReplyAsync(c.Id, "ok lock in until 6", Ct).ToListAsync(Ct);

        Assert.Equal(Now.Date.AddHours(18), focus.Current!.EndsAt.UtcDateTime);
        Assert.Contains("just started a focus session until 6 PM", model.LastRequest!.SystemInstruction, StringComparison.Ordinal);

        await service.StreamReplyAsync(c.Id, "stop focus", Ct).ToListAsync(Ct);
        Assert.Null(focus.Current);
    }

    [Fact]
    public async Task Game_mode_holds_reminders_while_something_is_fullscreen()
    {
        var morning = new FakeTimeProvider(new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero));
        var store = new GLINT.Infrastructure.Database.SqliteMemoryStore(new GLINT.Infrastructure.Database.SqliteDatabase(_dir.File("m.db")), morning);
        await store.SaveAsync(new MemoryItem { Kind = MemoryKind.Person, Title = "Riya", Birthday = new MonthDay(11, 3) }, Ct);
        var delivery = new Speaker();
        var reminders = new ReminderService(store, delivery, new Present(), new Silent(), _settings, morning, NullLogger<ReminderService>.Instance, _fg);

        _fg.Info = new ForegroundInfo("valorant", "VALORANT", true);
        await reminders.TickAsync(Ct);
        Assert.Empty(delivery.Said);

        _fg.Info = new ForegroundInfo("explorer", "Desktop", false);
        await reminders.TickAsync(Ct);
        Assert.Single(delivery.Said);
    }

    private sealed class Speaker : IReminderDelivery
    {
        public List<string> Said { get; } = [];
        public Task<bool> TrySpeakAsync(string text, CancellationToken ct = default) { Said.Add(text); return Task.FromResult(true); }
        public void Show(string title, string text) { }
    }

    private sealed class FakeForeground : IForegroundWatcher
    {
        public ForegroundInfo? Info { get; set; }
        public ForegroundInfo? Current() => Info;
    }

    private sealed class Present : IUserPresence { public TimeSpan IdleTime => TimeSpan.Zero; }

    private sealed class Silent : IDailyBriefings
    {
        public Task<string?> MorningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> EveningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }
}
