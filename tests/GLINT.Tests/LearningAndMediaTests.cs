using GLINT.Core.Agent;
using GLINT.Core.Assistant;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class LearningAndMediaTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir _dir = new();
    private readonly FakeComputer _pc = new();
    private readonly FakeMedia _media = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Media_markers_become_exact_commands()
    {
        Assert.Equal([MediaCommand.Play, MediaCommand.Next, MediaCommand.VolumeDown, MediaCommand.Pause],
            TaskMarker.Media("Sure. [[open: Spotify]] [[media: play]] [[ MEDIA : next song ]] [[media: quieter]] [[media: stop]] [[media: dance]]"));
        Assert.Equal("Playing it.", GLINT.Core.Voice.PointMarkers.Strip("Playing it. [[media: play]]"));
    }

    [Theory]
    // Seen live: the reply pointed at Play, twice, and nothing happened.
    [InlineData("Well, I asked you to go ahead and play something.", "My bad, let's hit play on that Frank Ocean right there.[[point:892,500:Play]]", true)]
    [InlineData("It still isn't playing. Click play.", "Got it, clicking that play button now.", true)]
    [InlineData("pause the music", "Pausing it for you.", true)]
    [InlineData("where's the play button?", "Right down here. [[point:892,500:Play]]", false)]   // a question: pointing is the answer
    [InlineData("play something", "Sure, what are you in the mood for?", false)]               // the reply asks back
    [InlineData("play something", "On it. [[media: play]]", false)]                             // already handled
    [InlineData("close notepad", "On it. [[do: close Notepad]]", false)]
    [InlineData("open spotify", "Opening it.", false)]                                         // Opener has its own fallback
    [InlineData("tell me a joke", "Why did the scarecrow win an award? Because he was outstanding in his field.", false)]
    public void Requests_the_reply_only_claimed_or_pointed_at_go_to_the_hands(string request, string reply, bool handed)
    {
        var task = TaskMarker.Implied(request, reply);
        if (handed) Assert.Equal(request, task);
        else Assert.Null(task);
    }

    [Theory]
    // Seen live: "play Blinding Lights by The Weeknd" â†’ [[open: Spotify]] [[media: play]], which would replay the last song.
    [InlineData("play Blinding Lights by The Weeknd", "Opening Spotify. [[open: Spotify]] [[media: play]]",
        "play \"Blinding Lights by The Weeknd\" on Spotify: open spotify:search:Blinding%20Lights%20by%20The%20Weeknd and play the result that best fits")]
    [InlineData("Play some lofi on YouTube.", "On it. [[media: play]]",
        "play \"lofi\" on YouTube: open youtube.com/results?search_query=lofi and play the video that best fits")]
    // Seen live: a mood answered with a plain resume.
    [InlineData("Sure, put on something chill to sleep to", "Opening Spotify. [[open: Spotify]] [[media: play]]",
        "play \"chill to sleep to\" on Spotify: open spotify:search:chill%20to%20sleep%20to and play the result that best fits")]
    [InlineData("open spotify and play some nice music", "Opening it. [[open: Spotify]] [[media: play]]", null)]
    [InlineData("play music", "Sure. [[media: play]]", null)]
    [InlineData("play it again", "Playing. [[media: play]]", null)]
    [InlineData("play Blinding Lights", "On it. [[do: in Spotify, play Blinding Lights]]", null)] // already handed over
    public void A_named_song_is_searched_for_not_resumed(string request, string reply, string? task) =>
        Assert.Equal(task, TaskMarker.NamedPlay(request, reply));

    [Fact]
    public async Task A_named_song_is_left_to_the_hands_instead_of_resuming_the_last_one()
    {
        _media.Now = new NowPlaying("White Ferrari", "Frank Ocean", "Spotify", Playing: false);
        var opener = new Opener(_pc, new FakeSettingsStore(), TimeProvider.System, NullLogger<Opener>.Instance, _media);

        await opener.OpenAsync("Sure. [[media: play]]", "play Blinding Lights", Ct, handsWillAct: true);
        Assert.Empty(_media.Sent);
        await opener.OpenAsync("Sure. [[media: play]]", "play Blinding Lights", Ct); // typed chat: no hands, so resume
        Assert.Single(_media.Sent);
    }

    [Fact]
    public async Task Open_and_play_waits_for_the_player_then_says_whats_playing()
    {
        _media.SessionAfter = 2; // Spotify takes a couple of polls to start
        _media.Now = new NowPlaying("White Ferrari", "Frank Ocean", "Spotify", Playing: false);
        var opener = new Opener(_pc, new FakeSettingsStore(), TimeProvider.System, NullLogger<Opener>.Instance, _media);

        var opened = await opener.OpenAsync("Putting your music on. [[open: Spotify]] [[media: play]]", "open spotify and play some music", Ct);

        Assert.Equal(["open Spotify"], _pc.Did);
        Assert.Equal([(MediaCommand.Play, "Spotify")], _media.Sent);
        Assert.Equal("Playing White Ferrari by Frank Ocean.", opened?.Say);
        Assert.Contains("(in Spotify)", opened!.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_to_resume_is_said_and_volume_changes_quietly()
    {
        var opener = new Opener(_pc, new FakeSettingsStore(), TimeProvider.System, NullLogger<Opener>.Instance, _media);

        Assert.Equal("There's nothing to resume there. Tell me a song, artist or playlist and I'll put it on.",
            (await opener.OpenAsync("Sure. [[media: play]]", "play music", Ct))?.Say);
        Assert.Null(await opener.OpenAsync("Louder it is. [[media: volume up]]", "turn it up", Ct));
        Assert.Equal(MediaCommand.VolumeUp, _media.Sent[^1].Command);
    }

    [Fact]
    public async Task Lessons_reach_the_hands_and_a_finished_task_teaches_them_a_new_one()
    {
        var store = new SqliteMemoryStore(new SqliteDatabase(_dir.File("m.db")), TimeProvider.System);
        await store.SaveAsync(new MemoryItem { Kind = MemoryKind.Lesson, Title = "My music is on Spotify, not YouTube." }, Ct);
        var model = new FakeChatModel();
        var prompts = new List<string>();
        var replies = new Queue<string>([
            """{"actions":[{"do":"key","keys":"playpause"}],"status":"continue"}""",
            """{"status":"done","message":"Playing.","learned":"Spotify: the playpause media key resumes the last song instantly."}"""]);
        model.Handler = (r, _) => { prompts.Add(r.SystemInstruction!); return FakeChatModel.Chunks(replies.Dequeue()); };
        var agent = new ComputerAgent(model, _pc, new FakeApproval(), new FakeSettingsStore(), new AssistantActivity(), TimeProvider.System,
            NullLogger<ComputerAgent>.Instance, store);

        Assert.Equal(AgentOutcome.Done, (await agent.RunAsync("play my music", _ => { }, null, Ct)).Outcome);

        Assert.Contains("- My music is on Spotify, not YouTube.", prompts[0], StringComparison.Ordinal);
        var lessons = (await store.ListAsync(Ct)).Where(m => m.Kind == MemoryKind.Lesson).Select(m => m.Title).ToList();
        Assert.Contains("Spotify: the playpause media key resumes the last song instantly.", lessons);
        Assert.Equal(2, lessons.Count);
    }

    [Fact]
    public void Taught_lessons_are_extracted_and_lead_the_memory_context()
    {
        var lesson = MemoryService.ToItem(new ExtractedMemory(null, "lesson", "When the user says 'study mode', open Notion and play lo-fi.",
            null, null, null, null, null, null, null));
        Assert.Equal(MemoryKind.Lesson, lesson?.Kind);

        var context = MemoryService.BuildContext([new MemoryItem { Kind = MemoryKind.Fact, Title = "Studies CSE" }, lesson!], [], DateTimeOffset.Now);
        Assert.StartsWith("What you remember", context, StringComparison.Ordinal);
        Assert.True(context.IndexOf("always follow these", StringComparison.Ordinal) < context.IndexOf("Studies CSE", StringComparison.Ordinal));
    }

    [Theory]
    // Seen live: [[open: spotify.com/search/relaxation%20sleep]] opened the web player, which wanted a login.
    [InlineData("spotify.com/search/relaxation%20sleep", "spotify:search:relaxation%20sleep")]
    [InlineData("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC?si=abc", "spotify:track:4uLU6hMCjMI75M1A2tKUQC")]
    [InlineData("open.spotify.com", "Spotify")]
    [InlineData("web.whatsapp.com", "WhatsApp")]
    [InlineData("youtube.com", null)]
    public void Web_links_for_installed_apps_open_the_app(string target, string? expected) =>
        Assert.Equal(expected, AppLinks.Prefer(target, ["Spotify", "WhatsApp", "Calculator"]));

    [Fact]
    public void Web_links_stay_web_links_when_the_app_isnt_installed() =>
        Assert.Null(AppLinks.Prefer("open.spotify.com/search/lofi", ["Calculator"]));

    [Fact]
    public void The_hands_are_told_what_changed_and_when_a_sign_in_is_in_the_way()
    {
        IReadOnlyList<WindowInfo> before = [new("Spotify Premium", "Spotify"), new("Notes - Notepad", "Notepad")];
        IReadOnlyList<WindowInfo> now = [new("Spotify â€“ Web Player - Google Chrome", "chrome"), new("Spotify Premium", "Spotify")];
        var aware = ComputerAgent.Awareness(before, now, [new UiElement("button", "Log in", 10, 10, 80, 30)]);

        Assert.Contains("New since your last actions: \"Spotify â€“ Web Player - Google Chrome\" (chrome)", aware, StringComparison.Ordinal);
        Assert.Contains("Gone since your last actions: \"Notes - Notepad\"", aware, StringComparison.Ordinal);
        Assert.Contains("asks to sign in", aware, StringComparison.Ordinal);
        Assert.Equal("", ComputerAgent.Awareness(null, now, [new UiElement("button", "Play", 1, 1, 9, 9)]));
    }

    [Fact]
    public async Task A_play_task_isnt_done_until_something_actually_plays()
    {
        // Seen live: "I've played Soothing Relaxation" while the web player sat behind a sign-in wall.
        _media.Now = null;
        var model = new FakeChatModel();
        var prompts = new List<string>();
        model.Handler = (r, _) =>
        {
            prompts.Add(((GLINT.Core.AI.TextPart)r.Messages[^1].Parts[1]).Text);
            return FakeChatModel.Chunks("""{"status":"done","message":"I've played Soothing Relaxation."}""");
        };
        var agent = new ComputerAgent(model, _pc, new FakeApproval(), new FakeSettingsStore(), new AssistantActivity(), TimeProvider.System,
            NullLogger<ComputerAgent>.Instance, media: _media);

        var result = await agent.RunAsync("play relaxing music on Spotify", _ => { }, null, Ct);

        Assert.Equal(AgentOutcome.Failed, result.Outcome);
        Assert.StartsWith("It isn't actually playing", result.Message, StringComparison.Ordinal);
        Assert.Contains("Media: nothing is playing", prompts[0], StringComparison.Ordinal);
        Assert.Contains("Not done: the Media line shows nothing playing", prompts[1], StringComparison.Ordinal);
    }

    private sealed class FakeMedia : IMediaControl
    {
        public NowPlaying? Now { get; set; }
        public int SessionAfter { get; set; }
        public List<(MediaCommand Command, string? App)> Sent { get; } = [];
        private int _polls;

        public Task<NowPlaying?> NowPlayingAsync(string? app = null, CancellationToken ct = default) =>
            Task.FromResult(++_polls > SessionAfter ? Now : null);

        public Task<bool> SendAsync(MediaCommand command, string? app = null, CancellationToken ct = default)
        {
            Sent.Add((command, app));
            if (command == MediaCommand.Play && Now is not null) Now = Now with { Playing = true };
            return Task.FromResult(Now is not null || command is MediaCommand.VolumeUp or MediaCommand.VolumeDown or MediaCommand.Mute);
        }
    }
}
