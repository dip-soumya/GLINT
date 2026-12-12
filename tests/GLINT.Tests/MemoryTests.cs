using GLINT.Core.AI;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GLINT.Tests;

public sealed class MemoryTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 3, 10, 0, 0, TimeSpan.Zero)); // a Tuesday, UTC "local"
    private readonly FakeChatModel _model = new();
    private readonly SqliteMemoryStore _store;
    private readonly MemoryService _sut;

    public MemoryTests()
    {
        _store = new SqliteMemoryStore(new SqliteDatabase(_dir.File("glint.db")), _time);
        _sut = new MemoryService(_store, _model, new FakeSettingsStore(), _time, NullLogger<MemoryService>.Instance);
    }

    public void Dispose()
    {
        _sut.Dispose();
        _dir.Dispose();
    }

    private void ModelReplies(string json) => _model.Handler = (_, _) => FakeChatModel.Chunks(json);

    [Theory]
    [InlineData("03-04", 3, 4)]
    [InlineData("1998-12-31", 12, 31)]
    [InlineData("02-29", 2, 29)]
    public void MonthDay_parses(string text, int month, int day)
    {
        Assert.True(MonthDay.TryParse(text, out var d));
        Assert.Equal(new MonthDay(month, day), d);
    }

    [Theory]
    [InlineData("13-01")]
    [InlineData("02-30")]
    [InlineData("March 4")]
    [InlineData("")]
    public void MonthDay_rejects_invalid(string text) => Assert.False(MonthDay.TryParse(text, out _));

    [Fact]
    public async Task Learns_people_and_events_from_a_message_in_json_mode()
    {
        ModelReplies("""
            {"save":[
              {"id":null,"kind":"person","title":"Riya","relationship":"friend","birthday":"03-04","detail":"loves F1"},
              {"kind":"event","title":"Infosys interview","date":"2026-03-06","time":"11:00"},
              {"kind":"event","title":"Some day","date":"soon"}],
             "forget":[]}
            """);

        Assert.Equal(2, await _sut.LearnAsync("my friend Riya's birthday is March 4, and I have an Infosys interview Friday at 11", Ct));

        var all = await _store.ListAsync(Ct);
        var riya = Assert.Single(all, m => m.Kind == MemoryKind.Person);
        Assert.Equal(("Riya", "friend", new MonthDay(3, 4), "loves F1"), (riya.Title, riya.Relationship, riya.Birthday!.Value, riya.Detail));
        var interview = Assert.Single(all, m => m.Kind == MemoryKind.Event); // the undated "event" was dropped
        Assert.Equal((new DateOnly(2026, 3, 6), new TimeOnly(11, 0)), (interview.Date!.Value, interview.Time!.Value));
        Assert.True(_model.LastRequest!.Options!.JsonOutput);
        Assert.Contains("2026-03-03", _model.LastRequest.Messages[0].Parts.OfType<TextPart>().Single().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Same_person_is_merged_and_forget_deletes()
    {
        var riya = await _store.SaveAsync(new MemoryItem { Kind = MemoryKind.Person, Title = "Riya", Birthday = new MonthDay(3, 4) }, Ct);
        var old = await _store.SaveAsync(new MemoryItem { Kind = MemoryKind.Fact, Title = "Learning Rust" }, Ct);
        ModelReplies($$"""{"save":[{"kind":"person","title":"riya","detail":"loves F1"}],"forget":[{{old.Id}}, 999]}""");

        Assert.Equal(2, await _sut.LearnAsync("Riya loves F1. Also forget the Rust thing.", Ct));

        var merged = Assert.Single(await _store.ListAsync(Ct));
        Assert.Equal((riya.Id, new MonthDay(3, 4), "loves F1"), (merged.Id, merged.Birthday!.Value, merged.Detail));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("```json\n{\"save\":[],\"forget\":[]}\n```")]
    [InlineData("""{"save":[{"kind":"alien","title":"x"}]}""")]
    public async Task Bad_or_empty_extractions_change_nothing(string reply)
    {
        ModelReplies(reply);
        Assert.Equal(0, await _sut.LearnAsync("hello there, how's it going?", Ct));
        Assert.Empty(await _store.ListAsync(Ct));
    }

    [Fact]
    public async Task Short_messages_are_not_sent_for_extraction()
    {
        Assert.Equal(0, await _sut.LearnAsync("hi", Ct));
        Assert.Null(_model.LastRequest);
    }

    [Fact]
    public async Task Context_lists_people_upcoming_events_and_facts_with_relative_days()
    {
        await _store.SaveAsync(new MemoryItem { Kind = MemoryKind.Person, Title = "Riya", Relationship = "friend", Birthday = new MonthDay(3, 4) }, Ct);
        await _store.SaveAsync(new MemoryItem { Kind = MemoryKind.Event, Title = "Interview", Date = new DateOnly(2026, 3, 6) }, Ct);
        await _store.SaveAsync(new MemoryItem { Kind = MemoryKind.Event, Title = "Old trip", Date = new DateOnly(2025, 1, 1) }, Ct);
        await _store.SaveAsync(new MemoryItem { Kind = MemoryKind.Fact, Title = "Building GLINT", Category = "project" }, Ct);

        var context = (await _sut.BuildContextAsync(_time.GetLocalNow(), Ct))!;

        Assert.Contains("Riya (friend) birthday 4 March (note: birthday tomorrow)", context, StringComparison.Ordinal);
        Assert.Contains("Interview Fri 6 Mar 2026 (in 3 days)", context, StringComparison.Ordinal);
        Assert.Contains("Building GLINT [project]", context, StringComparison.Ordinal);
        Assert.DoesNotContain("Old trip", context, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Personal_fields_are_encrypted_at_rest_and_plain_legacy_rows_still_read()
    {
        var db = new SqliteDatabase(_dir.File("sealed.db"));
        var sealedStore = new SqliteMemoryStore(db, _time, new GLINT.Infrastructure.Security.FieldCipher(new XorProtector()));
        await sealedStore.SaveAsync(new MemoryItem { Kind = MemoryKind.Person, Title = "Riya", Detail = "loves F1", Relationship = "friend" }, Ct);
        await sealedStore.MarkRemindedAsync("k", "It's Riya's birthday", Ct);
        await new SqliteMemoryStore(db, _time).SaveAsync(new MemoryItem { Kind = MemoryKind.Fact, Title = "Plain old fact" }, Ct);

        await using (var c = await db.OpenAsync(Ct))
        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT group_concat(title || coalesce(detail,'') || coalesce(relationship,''), '|') FROM memories; ";
            var raw = (string)(await cmd.ExecuteScalarAsync(Ct))!;
            Assert.DoesNotContain("Riya", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("F1", raw, StringComparison.Ordinal);
            Assert.Contains("Plain old fact", raw, StringComparison.Ordinal);
        }
        var read = await sealedStore.ListAsync(Ct);
        Assert.Equal(("Riya", "loves F1", "friend"), (read[0].Title, read[0].Detail, read[0].Relationship));
        Assert.Equal("Plain old fact", read[1].Title);
        Assert.Equal(["It's Riya's birthday"], await sealedStore.RemindersSinceAsync(DateTimeOffset.MinValue, Ct));
    }

    private sealed class XorProtector : GLINT.Infrastructure.Security.ISecretProtector
    {
        public byte[] Protect(byte[] plaintext) => [.. plaintext.Select(b => (byte)(b ^ 0x5A))];
        public byte[] Unprotect(byte[] ciphertext) => Protect(ciphertext);
    }

    [Fact]
    public async Task Empty_memory_adds_no_context() => Assert.Null(await _sut.BuildContextAsync(_time.GetLocalNow(), Ct));
}

public sealed class BriefingTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Morning = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero); // Wednesday
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new();
    private readonly DailyBriefings _sut;
    private readonly GLINT.Core.Conversations.IConversationStore _conversations;

    public BriefingTests()
    {
        _conversations = Db.Store(_dir);
        _sut = new DailyBriefings(_model, _conversations, new FakeSettingsStore(), NullLogger<DailyBriefings>.Instance);
    }

    public void Dispose() => _dir.Dispose();

    private static readonly MemoryItem[] Items =
    [
        new() { Id = 1, Kind = MemoryKind.Person, Title = "Riya", Relationship = "friend", Birthday = new MonthDay(3, 4) },
        new() { Id = 2, Kind = MemoryKind.Person, Title = "Mom and Dad", Anniversary = new MonthDay(3, 7) },
        new() { Id = 3, Kind = MemoryKind.Event, Title = "Interview", Date = new DateOnly(2026, 3, 5), Time = new TimeOnly(11, 0) },
        new() { Id = 4, Kind = MemoryKind.Event, Title = "Exam", Date = new DateOnly(2026, 4, 1) }
    ];

    [Fact]
    public void Agenda_is_ordered_and_bounded_by_the_window()
    {
        var today = DateOnly.FromDateTime(Morning.DateTime);
        Assert.Equal(["Riya's birthday (friend)"], DailyBriefings.Agenda(Items, today, today));
        Assert.Equal(["Interview at 11:00 AM tomorrow", "Mom and Dad's anniversary on Saturday"],
            DailyBriefings.Agenda(Items, today.AddDays(1), today.AddDays(7), today));
    }

    [Fact]
    public async Task Morning_brief_gives_the_model_the_facts_and_returns_its_words()
    {
        _model.Handler = (_, _) => FakeChatModel.Chunks("Morning! ", "Wish Riya today.");
        Assert.Equal("Morning! Wish Riya today.", await _sut.MorningAsync(Items, Morning, Ct));
        var facts = _model.LastRequest!.Messages[0].Parts.OfType<TextPart>().Single().Text;
        Assert.Contains("- Riya's birthday (friend)", facts, StringComparison.Ordinal);
        Assert.Contains("- Interview at 11:00 AM tomorrow", facts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Model_failure_falls_back_to_a_plain_brief()
    {
        _model.Handler = (_, _) => FakeChatModel.FailAfter("", AiErrorKind.RateLimited);
        var text = await _sut.MorningAsync(Items, Morning, Ct);
        Assert.StartsWith("Good morning! Today: Riya's birthday (friend).", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_coming_up_or_said_means_no_briefing_and_no_model_call()
    {
        Assert.Null(await _sut.MorningAsync([Items[3]], Morning, Ct));
        Assert.Null(await _sut.EveningAsync([], Morning.AddHours(12), Ct));
        Assert.Null(_model.LastRequest);
    }

    [Fact]
    public async Task Evening_recap_includes_what_was_said_today()
    {
        var c = await _conversations.CreateAsync("x", Ct);
        await _conversations.AppendMessageAsync(c.Id, ChatRole.User, "i'll finish the orb tonight", GLINT.Core.Conversations.MessageStatus.Complete, Ct);
        _model.Handler = (_, _) => FakeChatModel.Chunks("Good day.");
        Assert.Equal("Good day.", await _sut.EveningAsync([], DateTimeOffset.UtcNow, Ct));
        Assert.Contains("i'll finish the orb tonight", _model.LastRequest!.Messages[0].Parts.OfType<TextPart>().Single().Text, StringComparison.Ordinal);
    }
}

public sealed class ReminderTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly MemoryItem Riya = new() { Id = 1, Kind = MemoryKind.Person, Title = "Riya", Birthday = new MonthDay(3, 4) };
    private static readonly MemoryItem Parents = new() { Id = 2, Kind = MemoryKind.Person, Title = "Mom and Dad", Anniversary = new MonthDay(3, 5) };
    private static readonly MemoryItem Interview = new() { Id = 3, Kind = MemoryKind.Event, Title = "Infosys interview", Date = new DateOnly(2026, 3, 4), Time = new TimeOnly(11, 0) };

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 3, day, hour, minute, 0, TimeSpan.Zero);

    private static IEnumerable<string> Due(DateTimeOffset now, params MemoryItem[] items) => ReminderPlanner.Due(items, now).Select(r => r.Key);

    [Fact]
    public void Birthday_is_announced_from_the_morning_of_the_day_and_heads_up_the_evening_before()
    {
        Assert.Empty(Due(At(3, 18), Riya));
        Assert.Equal(["birthday-eve:1:2026"], Due(At(3, 19), Riya));
        Assert.Empty(Due(At(4, 8, 59), Riya));
        Assert.Equal(["birthday:1:2026"], Due(At(4, 9), Riya));
        Assert.Equal(["birthday:1:2026"], Due(At(4, 23, 59), Riya));
        Assert.Empty(Due(At(5, 9), Riya));
    }

    [Fact]
    public void Anniversary_works_like_a_birthday()
    {
        var r = Assert.Single(ReminderPlanner.Due([Parents], At(5, 10)));
        Assert.Equal("It's Mom and Dad's anniversary today. Make sure you wish them!", r.Speech);
    }

    [Fact]
    public void Event_gets_evening_before_morning_of_and_an_hour_before_until_it_starts()
    {
        Assert.Equal(["event-eve:3:2026-03-04"], Due(At(3, 20), Interview));
        Assert.Equal(["event-day:3:2026-03-04"], Due(At(4, 9, 30), Interview)); // 11:00 - 90 min
        Assert.Equal(["event-day:3:2026-03-04", "event-hour:3:2026-03-04"], Due(At(4, 10, 15), Interview));
        Assert.Empty(Due(At(4, 11), Interview));
        Assert.Contains("at 11 AM", ReminderPlanner.Due([Interview], At(3, 20)).Single().Speech, StringComparison.Ordinal);
    }

    [Fact]
    public void Interviews_get_a_mock_interview_offer_the_evening_before()
    {
        Assert.Equal("Reminder: Infosys interview is tomorrow at 11 AM. Want to do a quick mock interview tonight? Just say yes.",
            ReminderPlanner.Due([Interview], At(3, 19)).Single().Speech);
        var trip = Interview with { Title = "Goa trip" };
        Assert.EndsWith("Want to prep tonight?", ReminderPlanner.Due([trip], At(3, 19)).Single().Speech, StringComparison.Ordinal);
    }

    [Fact]
    public void Edited_memories_are_validated_per_kind()
    {
        var person = new MemoryItem { Id = 5, Kind = MemoryKind.Person, Title = "Riya", Birthday = new MonthDay(3, 4) };
        var fields = GLINT.Presentation.ViewModels.MemoryViewModel.FieldsOf(person);
        Assert.Equal("03-04", fields.Birthday);

        var (ok, error) = GLINT.Presentation.ViewModels.MemoryViewModel.Apply(person,
            fields with { Title = " Riya S ", Birthday = "03-05", Detail = "loves F1", Date = "2026-01-01" });
        Assert.Null(error);
        Assert.Equal(("Riya S", new MonthDay(3, 5), "loves F1", (DateOnly?)null), (ok!.Title, ok.Birthday!.Value, ok.Detail, ok.Date));

        Assert.NotNull(GLINT.Presentation.ViewModels.MemoryViewModel.Apply(person, fields with { Birthday = "March 5" }).Error);
        Assert.NotNull(GLINT.Presentation.ViewModels.MemoryViewModel.Apply(Interview, GLINT.Presentation.ViewModels.MemoryViewModel.FieldsOf(Interview) with { Date = "" }).Error);
        Assert.NotNull(GLINT.Presentation.ViewModels.MemoryViewModel.Apply(Interview, GLINT.Presentation.ViewModels.MemoryViewModel.FieldsOf(Interview) with { Time = "11am" }).Error);
    }

    [Fact]
    public void Leap_day_birthdays_fall_on_28_February_in_other_years()
    {
        var leap = Riya with { Birthday = new MonthDay(2, 29) };
        Assert.Equal(["birthday:1:2026"], ReminderPlanner.Due([leap], new DateTimeOffset(2026, 2, 28, 10, 0, 0, TimeSpan.Zero)).Select(r => r.Key));
    }

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeDelivery _delivery = new();
    private readonly FakePresence _presence = new();
    private readonly FakeSettingsStore _settings = new();
    private readonly FakeBriefings _briefings = new();
    private SqliteMemoryStore? _store;

    public void Dispose() => _dir.Dispose();

    private async Task<ReminderService> ServiceAsync(DateTimeOffset now, params MemoryItem[] items)
    {
        _time.SetUtcNow(now);
        _store = new SqliteMemoryStore(new SqliteDatabase(_dir.File("glint.db")), _time);
        foreach (var m in items) await _store.SaveAsync(m with { Id = 0 }, Ct);
        return new ReminderService(_store, _delivery, _presence, _briefings, _settings, _time, NullLogger<ReminderService>.Instance);
    }

    [Fact]
    public async Task Due_reminder_is_spoken_and_shown_once_even_across_ticks()
    {
        var sut = await ServiceAsync(At(4, 9, 5), Riya);
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);

        var said = Assert.Single(_delivery.Spoken);
        Assert.StartsWith("Hey, it's Riya's birthday today!", said, StringComparison.Ordinal);
        Assert.Single(_delivery.Shown);
        Assert.Equal([said], await _store!.RemindersSinceAsync(At(4, 0), Ct));
    }

    [Fact]
    public async Task Late_start_says_only_the_most_specific_reminder_for_an_event()
    {
        var sut = await ServiceAsync(At(4, 10, 30), Interview);
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);
        Assert.Equal(["Infosys interview starts in an hour. Time to get ready."], _delivery.Spoken);
    }

    [Fact]
    public async Task Away_user_gets_a_notification_now_and_the_voice_when_back()
    {
        var sut = await ServiceAsync(At(4, 9, 5), Riya);
        _presence.IdleTime = TimeSpan.FromMinutes(20);
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);
        Assert.Empty(_delivery.Spoken);
        Assert.Single(_delivery.Shown);

        _presence.IdleTime = TimeSpan.Zero;
        await sut.TickAsync(Ct);
        Assert.Single(_delivery.Spoken);
    }

    [Fact]
    public async Task Busy_or_quiet_hours_defer_delivery()
    {
        var sut = await ServiceAsync(At(4, 9, 5), Riya);
        _delivery.Busy = true;
        await sut.TickAsync(Ct);
        Assert.Empty(_delivery.Spoken);
        Assert.False(await _store!.WasRemindedAsync("birthday:1:2026", Ct) || await _store.WasRemindedAsync("birthday:" + (await _store.ListAsync(Ct))[0].Id + ":2026", Ct));

        _delivery.Busy = false;
        await _settings.SaveAsync(_settings.Current with { QuietFromHour = 9, QuietUntilHour = 10 }, Ct);
        await sut.TickAsync(Ct);
        Assert.Empty(_delivery.Spoken);
    }

    [Theory]
    [InlineData(23, 8, 23, true)]
    [InlineData(23, 8, 3, true)]
    [InlineData(23, 8, 8, false)]
    [InlineData(13, 15, 14, true)]
    [InlineData(9, 9, 9, false)]
    public void Quiet_hours_wrap_midnight(int from, int until, int hour, bool quiet)
        => Assert.Equal(quiet, ReminderService.InQuietHours(At(4, hour), new GlintSettings { QuietFromHour = from, QuietUntilHour = until }));

    [Fact]
    public void Gift_ideas_are_offered_three_evenings_before_a_birthday()
    {
        var r = Assert.Single(ReminderPlanner.Due([Riya], At(1, 19, 30)));
        Assert.Equal(("birthday-gift:1:2026", "Riya's birthday is on Wednesday. Want some gift ideas?"), (r.Key, r.Speech));
    }

    [Fact]
    public async Task Morning_brief_is_spoken_once_and_replaces_todays_birthday_reminder()
    {
        _briefings.Morning = "Good morning! It's Riya's birthday today.";
        var sut = await ServiceAsync(At(4, 9, 5), Riya);
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);
        Assert.Equal(["Good morning! It's Riya's birthday today."], _delivery.Spoken);
        Assert.Equal(1, _briefings.MorningCalls);
    }

    [Fact]
    public async Task Nothing_to_brief_asks_the_model_once_and_says_nothing()
    {
        var sut = await ServiceAsync(At(6, 10));
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);
        Assert.Empty(_delivery.Spoken);
        Assert.Equal(1, _briefings.MorningCalls);
        Assert.Empty(await _store!.RemindersSinceAsync(At(6, 0), Ct)); // bookkeeping isn't shown as "reminders given"
    }

    [Fact]
    public async Task Nightly_recap_is_spoken_in_its_window_unless_turned_off()
    {
        _briefings.Evening = "You worked on GLINT all day. Sleep well.";
        await _settings.SaveAsync(_settings.Current with { NightlyRecap = false }, Ct);
        var sut = await ServiceAsync(At(6, 21, 30));
        await sut.TickAsync(Ct);
        Assert.Empty(_delivery.Spoken);

        await _settings.SaveAsync(_settings.Current with { NightlyRecap = true }, Ct);
        await sut.TickAsync(Ct);
        Assert.Equal(["You worked on GLINT all day. Sleep well."], _delivery.Spoken);
    }

    [Fact]
    public void Sleep_nudge_is_firm_with_an_early_event_and_gentle_otherwise()
    {
        var today = new DateOnly(2026, 3, 4);
        Assert.Equal("It's 12:45, and you've got Infosys interview at 11 AM. Go to sleep, seriously. We'll prep in the morning.",
            ReminderService.SleepNudge([Interview], today, new TimeOnly(0, 45)));
        Assert.Null(ReminderService.SleepNudge([], today, new TimeOnly(1, 30)));      // nothing early: wait until 2
        Assert.StartsWith("It's 2:10.", ReminderService.SleepNudge([], new DateOnly(2026, 3, 6), new TimeOnly(2, 10)), StringComparison.Ordinal);
        var evening = Interview with { Time = new TimeOnly(18, 0) };
        Assert.Null(ReminderService.SleepNudge([evening], today, new TimeOnly(1, 0))); // an evening event isn't "early"
    }

    [Fact]
    public async Task Sleep_nudge_speaks_in_quiet_hours_only_when_the_user_is_active_and_once_a_night()
    {
        var sut = await ServiceAsync(At(4, 2, 30));
        _presence.IdleTime = TimeSpan.FromMinutes(10);
        await sut.TickAsync(Ct);
        Assert.Empty(_delivery.Spoken);

        _presence.IdleTime = TimeSpan.FromSeconds(5);
        await sut.TickAsync(Ct);
        await sut.TickAsync(Ct);
        Assert.Single(_delivery.Spoken);

        await _settings.SaveAsync(_settings.Current with { SleepNudge = false }, Ct);
        _time.SetUtcNow(At(5, 2, 30));
        await sut.TickAsync(Ct);
        Assert.Single(_delivery.Spoken);
    }

    private sealed class FakeBriefings : IDailyBriefings
    {
        public string? Morning { get; set; }
        public string? Evening { get; set; }
        public int MorningCalls { get; private set; }
        public Task<string?> MorningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default)
        {
            MorningCalls++;
            return Task.FromResult(Morning);
        }
        public Task<string?> EveningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default) => Task.FromResult(Evening);
    }

    private sealed class FakeDelivery : IReminderDelivery
    {
        public bool Busy { get; set; }
        public List<string> Spoken { get; } = [];
        public List<string> Shown { get; } = [];
        public Task<bool> TrySpeakAsync(string text, CancellationToken ct = default)
        {
            if (!Busy) Spoken.Add(text);
            return Task.FromResult(!Busy);
        }
        public void Show(string title, string text) => Shown.Add(text);
    }

    private sealed class FakePresence : IUserPresence
    {
        public TimeSpan IdleTime { get; set; }
    }
}
