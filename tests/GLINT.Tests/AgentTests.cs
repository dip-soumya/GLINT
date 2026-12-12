using GLINT.Core.Agent;
using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class ComputerAgentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeChatModel _model = new();
    private readonly FakeComputer _pc = new();
    private readonly FakeApproval _approval = new();
    private readonly ComputerAgent _sut;

    public ComputerAgentTests() => _sut = NewAgent(_model, _pc, _approval);

    internal static ComputerAgent NewAgent(FakeChatModel model, FakeComputer pc, FakeApproval approval, GlintSettings? settings = null) =>
        new(model, pc, approval, new FakeSettingsStore(settings), new AssistantActivity(), TimeProvider.System, NullLogger<ComputerAgent>.Instance);

    /// <summary>Replies with the given JSON objects in turn, recording each prompt.</summary>
    private List<string> Script(params string[] replies)
    {
        var prompts = new List<string>();
        _model.Handler = (request, _) =>
        {
            Assert.True(request.Options?.JsonOutput);
            Assert.IsType<ImagePart>(request.Messages[^1].Parts[0]); // a fresh screenshot every step
            prompts.Add(((TextPart)request.Messages[^1].Parts[1]).Text);
            return FakeChatModel.Chunks(replies[Math.Min(prompts.Count, replies.Length) - 1]);
        };
        return prompts;
    }

    [Fact]
    public async Task Acts_on_the_screen_then_reports_what_it_did_next_step()
    {
        var prompts = Script(
            """{"see":"desktop","actions":[{"do":"click","point":[500,250],"label":"Start"},{"do":"type","text":"hello\n"},{"do":"key","keys":"ctrl+s"}],"status":"continue"}""",
            """```json\n{"status":"done","message":"Saved it."}\n```""");
        var pointed = new List<ScreenPoint>();

        var result = await _sut.RunAsync("type hello and save", _ => { }, pointed.Add, Ct);

        Assert.Equal(new AgentResult(AgentOutcome.Done, "Saved it."), result);
        Assert.Equal(["click 500,500 Left x1", "type hello\n", "key ctrl+s"], _pc.Did); // [y,x] 0–1000 mapped onto 2000×1000
        Assert.Equal(new ScreenPoint(1, 500, 500, "Start"), Assert.Single(pointed));
        Assert.Contains("1. clicked Start at [500,250]", prompts[1], StringComparison.Ordinal);
        Assert.Contains("1. pressed ctrl+s", prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commands_downloads_and_replacing_files_need_the_users_ok()
    {
        _pc.Files.Add("C:/Docs/old.txt");
        var prompts = Script(
            """{"actions":[{"do":"write_file","path":"new.txt","content":"a"},{"do":"run","command":"Remove-Item x"}],"status":"continue"}""",
            """{"actions":[{"do":"write_file","path":"old.txt","content":"b"},{"do":"download","url":"https://example.com/a.zip"}],"status":"continue"}""",
            """{"status":"failed","message":"Okay, I left it."}""");
        var said = new List<string>();

        var result = await _sut.RunAsync("tidy up", said.Add, null, Ct);

        Assert.Equal(AgentOutcome.Failed, result.Outcome);
        Assert.Equal(["write C:/Docs/new.txt"], _pc.Did); // a new file needs no OK; nothing refused ran
        Assert.Equal(2, _approval.Asked.Count);
        Assert.Contains("Remove-Item x", _approval.Asked[0], StringComparison.Ordinal);
        Assert.Contains("C:/Docs/old.txt", _approval.Asked[1], StringComparison.Ordinal);
        Assert.Contains("the user said no to running that command", prompts[1], StringComparison.Ordinal);
        Assert.Contains("I need your OK", said[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gives_up_after_repeated_unusable_replies_and_never_finishes_on_a_failed_action()
    {
        Script("sorry, I can't", "nope", "still no");
        Assert.Equal(AgentOutcome.Failed, (await _sut.RunAsync("x", _ => { }, null, Ct)).Outcome);

        var prompts = Script(
            """{"actions":[{"do":"click","point":[1]}],"status":"done","message":"Done!"}""",
            """{"status":"done","message":"Now it's done."}""");
        Assert.Equal("Now it's done.", (await _sut.RunAsync("x", _ => { }, null, Ct)).Message);
        Assert.Contains("click failed: \"point\" must be [y, x]", prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listed_controls_are_clicked_and_typed_into_exactly_by_id()
    {
        _pc.Elements.AddRange([
            new("field", "", 100, 900, 1000, 40, Focused: true),
            new("button", "Send", 1800, 900, 100, 50),
            new("button", "Off screen", 2500, 100, 100, 50)]);
        var prompts = Script(
            """{"actions":[{"do":"type","element":1,"text":"I love you"},{"do":"click","element":1,"label":"send"},{"do":"click","element":3}],"status":"continue"}""",
            """{"status":"done","message":"Sent."}""");
        var pointed = new List<ScreenPoint>();

        await _sut.RunAsync("text Jiggly; the user confirmed sending", _ => { }, pointed.Add, Ct);

        Assert.Contains("1 field \"\" [920,300] (focused)\n2 button \"Send\" [925,925]\nDone so far", prompts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Off screen", prompts[0], StringComparison.Ordinal); // its middle isn't on the screenshot
        Assert.Equal(["click 600,920 Left x1", "type I love you", "click 1850,925 Left x1"], _pc.Did);
        Assert.Equal(["field", "Send"], pointed.Select(p => p.Label));
        Assert.Contains("typed \"I love you\" into field \"\" (control 1)", prompts[1], StringComparison.Ordinal);
        Assert.Contains("clicked button \"Send\" (control 2; you wrote 1, which is \"\")", prompts[1], StringComparison.Ordinal); // the label wins
        Assert.Contains("click failed: there's no control 3 in this step's list", prompts[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dbms assignment | pdf", "dbms assignment", FileKind.Pdf)]
    [InlineData("DBMS pdf", "dbms", FileKind.Pdf)]                    // a kind word among the words becomes the kind
    [InlineData("resume | Documents", "resume", FileKind.Document)]
    [InlineData("pdf", "pdf", FileKind.Any)]                          // ...unless it's the only word
    [InlineData("goa' OR 1=1 | photos", "goa or 11", FileKind.Image)] // nothing that could break a query survives
    [InlineData("unit-3 c#_notes.txt | weird", "unit-3 c_notes.txt", FileKind.Any)]
    public void File_queries_take_safe_words_and_a_kind(string marker, string words, FileKind kind) =>
        Assert.Equal(new FileQuery(words, kind), FileQuery.Parse(marker));

    [Fact]
    public async Task Hands_can_search_files_too()
    {
        _pc.Found.Add(new(@"C:\Users\me\Downloads\cv.pdf", DateTimeOffset.Now));
        var prompts = Script(
            """{"actions":[{"do":"find","words":"cv","kind":"pdf"}],"status":"continue"}""",
            """{"status":"done","message":"Found it."}""");

        await _sut.RunAsync("attach my cv", _ => { }, null, Ct);

        Assert.Contains("found for \"cv\":\n- C:\\Users\\me\\Downloads\\cv.pdf", prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public void File_ages_are_said_the_way_people_say_them()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 11, 6, 15, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        var opener = new Opener(_pc, new FakeSettingsStore(), time, NullLogger<Opener>.Instance);
        var now = time.GetUtcNow();

        Assert.Equal(["today", "yesterday", "3 days ago", "last week", "2 weeks ago", "in September", "in 2024"],
            ((int[])[0, 1, 3, 9, 20, 60, 700]).Select(d => opener.Ago(now.AddDays(-d))));
    }

    [Fact]
    public async Task Actions_use_their_own_model_when_one_is_set()
    {
        var model = new FakeChatModel();
        var used = new List<string>();
        model.Handler = (r, _) => { used.Add(r.Model); return FakeChatModel.Chunks("""{"status":"done","message":"ok"}"""); };

        await NewAgent(model, _pc, _approval).RunAsync("x", _ => { }, null, Ct);
        await NewAgent(model, _pc, _approval, new GlintSettings { ActionModel = "gemini-3.5-flash" }).RunAsync("x", _ => { }, null, Ct);

        Assert.Equal([GlintSettings.DefaultModel, "gemini-3.5-flash"], used);
    }

    [Fact]
    public async Task Windows_are_listed_and_closed_by_title_never_blindly()
    {
        var prompts = Script(
            """{"actions":[{"do":"key","keys":"Alt + F4"}],"status":"continue"}""",
            """{"actions":[{"do":"close","window":"Untitled - Notepad"}],"status":"done","message":"Closed."}""",
            """{"status":"done","message":"Closed."}""");

        var result = await _sut.RunAsync("close notepad", _ => { }, null, Ct);

        Assert.Contains("- \"Untitled - Notepad\" (Notepad)  <- in front\n- \"Inbox - Outlook\" (OUTLOOK)", prompts[0], StringComparison.Ordinal);
        Assert.Contains("Alt + F4 isn't allowed", prompts[1], StringComparison.Ordinal);
        // "done" alongside actions is unchecked, so it takes one more look at the screen before finishing.
        Assert.Contains("You said \"done\" before seeing the result", prompts[2], StringComparison.Ordinal);
        Assert.Equal(3, prompts.Count);
        Assert.Equal(new AgentResult(AgentOutcome.Done, "Closed."), result);
        Assert.Equal(["close Untitled - Notepad"], _pc.Did);
    }

    [Fact]
    public async Task Texts_and_emails_open_ready_to_send_but_are_never_sent_by_the_link()
    {
        var prompts = Script(
            """{"actions":[{"do":"whatsapp","phone":"98765 43210","text":"running late, 10 min"},{"do":"email","to":"prof@uni.edu","subject":"Extension","body":"Dear Prof,\nCould I"}],"status":"continue"}""",
            """{"actions":[{"do":"whatsapp","text":"hi"}],"status":"ask","message":"Send it?"}""",
            """{"status":"ask","message":"It's ready for Rahul. Send it?"}""");

        var result = await _sut.RunAsync("text Rahul and mail the prof", _ => { }, null, Ct);

        Assert.Equal(new AgentResult(AgentOutcome.Asked, "It's ready for Rahul. Send it?"), result);
        Assert.Equal([
            "open whatsapp://send?phone=919876543210&text=running%20late%2C%2010%20min",
            "open mailto:prof@uni.edu?subject=Extension&body=Dear%20Prof%2C%0ACould%20I"], _pc.Did);
        Assert.Contains("(not sent)", prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Message_links_handle_gmail_lists_and_bad_input()
    {
        Assert.Equal("https://mail.google.com/mail/?view=cm&fs=1&to=a%40b.com%2Cc%40d.com&su=Hi&body=",
            MessageLinks.Email(Core.Settings.MailApp.Gmail, "a@b.com,c@d.com", "Hi", null));
        Assert.Null(MessageLinks.Email(Core.Settings.MailApp.Default, "a@b.com", "x", new string('y', 3_000))); // too long for mailto
        Assert.Null(MessageLinks.WhatsApp("Rahul", "hi"));
        Assert.StartsWith("whatsapp://send?phone=447700900123&", MessageLinks.WhatsApp("+44 7700 900123", "hi"), StringComparison.Ordinal);
    }

    [Fact]
    public void Task_markers_are_found_stripped_and_kept_whole_when_speaking()
    {
        const string reply = "On it. [[do: open Notepad. Type \"hi\".]]";
        Assert.Equal("open Notepad. Type \"hi\".", TaskMarker.Find(reply));
        Assert.Equal("On it.", PointMarkers.Strip(reply));
        var chunker = new SentenceChunker();
        Assert.Equal(["On it."], chunker.Append("On it. [[do: open Notepad. Type"));
        Assert.Empty(chunker.Append(" hi.]]"));
        Assert.Null(chunker.Flush());
        Assert.Equal(["On it."], chunker.Append("On it. [[do: click [[point:5,5:Send]]. Then type hi. ]] "));
        Assert.Null(chunker.Flush());

        Assert.Equal("click on the chat with Jiggly, type \"I love you\" and press enter", // a pointer inside the task (seen live)
            TaskMarker.Find("On it. [[do: click on the chat with Jiggly [[point:580,260:Jiggly chat]], type \"I love you\" and press enter]]"));

        const string opens = "Opening both. [[open: Spotify]] [[ OPEN : youtube.com ]] [[open: spotify]]";
        Assert.Equal(["Spotify", "youtube.com"], TaskMarker.Opens(opens));
        Assert.Null(TaskMarker.Find(opens));
        Assert.Equal("Opening both.", PointMarkers.Strip(opens));
    }

    [Theory]
    [InlineData("chrome", "Google Chrome")]
    [InlineData("calc", "Calculator")]
    [InlineData("word", "Word")]
    [InlineData("the spotify app", "Spotify")]
    [InlineData("vs code", "Visual Studio Code")]
    [InlineData("fortnite", null)]
    [InlineData("visual studio code", "Visual Studio Code")]
    [InlineData("whatsapp", "WhatsApp")]
    public void Spoken_app_names_find_the_installed_app(string query, string? expected)
    {
        string[] installed = ["Google Chrome", "Calculator", "Word", "WordPad", "Spotify", "Uninstall Spotify", "Visual Studio Code",
            "Visual Studio Code Help", "WhatsApp", "WhatsApp Beta Website"];
        Assert.Equal(expected, AppNames.Best(installed, query));
    }

    [Fact]
    public void Long_logs_keep_the_newest_steps()
    {
        var log = Enumerable.Range(1, 400).Select(i => $"{i}. {new string('x', 100)}").ToList();
        var recent = ComputerAgent.RecentLog(log);
        Assert.StartsWith("(earlier steps omitted)", recent, StringComparison.Ordinal);
        Assert.EndsWith("400. " + new string('x', 100), recent, StringComparison.Ordinal);
        Assert.True(recent.Length <= ComputerAgent.LogBudget + 30);
    }
}

public sealed class VoiceActionTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new();
    private readonly SpeechLog _tts = new();
    private readonly IConversationStore _store;
    private readonly FakeComputer _pc = new();
    private readonly VoiceAssistant _sut;
    private readonly FakeSettingsStore _settings = new();

    public VoiceActionTests()
    {
        _store = Db.Store(_dir);
        var settings = _settings;
        var activity = new AssistantActivity();
        var conversations = new ConversationService(_model, _store, settings, activity, NoMemory.Instance, TimeProvider.System, NullLogger<ConversationService>.Instance);
        _sut = new VoiceAssistant(conversations, new LoudMic(), new SaysOpenNotepad(), _tts, new OneScreen(), new NoClipboard(), settings, activity,
            TimeProvider.System, NullLogger<VoiceAssistant>.Instance, ComputerAgentTests.NewAgent(_model, _pc, new FakeApproval()),
            new Opener(_pc, settings, TimeProvider.System, NullLogger<Opener>.Instance));
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task A_handed_over_task_is_done_and_the_result_spoken_and_remembered()
    {
        var steps = 0;
        _model.Handler = (r, _) => r.Options?.JsonOutput == true
            ? FakeChatModel.Chunks(++steps == 1
                ? """{"actions":[{"do":"open","target":"notepad"}],"status":"continue"}"""
                : """{"status":"done","message":"Notepad's open."}""")
            : FakeChatModel.Chunks("On it.", " [[do: open Notepad.", " Then wait.]]");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(["On it.", "Notepad's open."], _tts.Spoken);
        Assert.StartsWith("Task: open Notepad. Then wait.", ((TextPart)_model.LastRequest!.Messages[0].Parts[1]).Text, StringComparison.Ordinal);
        var conversation = (await _store.ListAsync(1, Ct)).Single();
        Assert.Equal("Notepad's open.", (await _store.GetMessagesAsync(conversation.Id, 10, Ct))[^1].Text);
    }

    [Fact]
    public async Task Opening_an_app_is_instant_and_a_missing_one_is_said()
    {
        _pc.Missing.Add("Fortnite");
        _model.Handler = (_, _) => FakeChatModel.Chunks("Opening them.", " [[open: Spotify]] [[open: Fortnite]]");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(["open Spotify", "find fortnite Any"], _pc.Did); // not an app, so maybe a file
        Assert.Equal(["Opening them.", "I couldn't find Fortnite on this PC."], _tts.Spoken);
        Assert.Contains("[[open:", _model.LastRequest!.SystemInstruction, StringComparison.Ordinal); // no agent round trip
    }

    [Fact]
    public async Task Finding_a_file_opens_the_best_match_and_remembers_the_others()
    {
        _pc.Found.AddRange([
            new(@"C:\Users\me\Downloads\DBMS Assignment 3.pdf", DateTimeOffset.Now),
            new(@"C:\Users\me\OneDrive\Desktop\dbms notes.pdf", DateTimeOffset.Now.AddDays(-1))]);
        _model.Handler = (_, _) => FakeChatModel.Chunks("Looking for it.", " [[find: dbms assignment | pdf]]");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(["find dbms assignment Pdf", @"open C:\Users\me\Downloads\DBMS Assignment 3.pdf"], _pc.Did);
        Assert.Equal(["Looking for it.", "Opening \"DBMS Assignment 3\" from Downloads, last changed today. There is 1 more match if it's not the right one."],
            _tts.Spoken);
        var conversation = (await _store.ListAsync(1, Ct)).Single();
        // The full list stays in the conversation, so "no, the other one" can be opened by path next turn.
        Assert.Contains(@"2. C:\Users\me\OneDrive\Desktop\dbms notes.pdf (changed yesterday)", (await _store.GetMessagesAsync(conversation.Id, 10, Ct))[^1].Text, StringComparison.Ordinal);

        _pc.Found.Clear();
        _model.Handler = (_, _) => FakeChatModel.Chunks("Looking.", " [[find: goa trip | photo]]");
        _sut.BeginListening();
        await _sut.EndListeningAsync();
        Assert.Equal("I couldn't find an image matching \"goa trip\" on this PC.", _tts.Spoken[^1]);
    }

    [Fact]
    public async Task A_made_up_path_is_searched_for_and_the_users_own_file_wins()
    {
        // Seen live: "open my resume" → a guessed path that didn't exist, read out loud instead of opened.
        const string guess = @"C:\Users\me\OneDrive\Desktop\Resume.pdf";
        _pc.Missing.Add(guess);
        _pc.Found.AddRange([
            new(@"C:\Users\me\Downloads\Shouraya_Resume.pdf", DateTimeOffset.Now),
            new(@"C:\Users\me\Downloads\Soumyadip_Das_Resume.pdf", DateTimeOffset.Now.AddDays(-3))]);
        await _settings.SaveAsync(_settings.Current with { UserName = "Soumyadip Das" }, Ct);
        _model.Handler = (_, _) => FakeChatModel.Chunks("Opening your resume.", $" [[open: {guess}]]");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(["find resume Pdf", @"open C:\Users\me\Downloads\Soumyadip_Das_Resume.pdf"], _pc.Did);
        Assert.DoesNotContain(_tts.Spoken, s => s.Contains(@"C:\", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Open_requests_still_open_when_the_reply_forgets_its_marker()
    {
        // Seen live twice: "Open the last COA PDF." → "Opening it." with no marker, and nothing opened.
        _pc.Missing.Add("the last COA PDF");
        _pc.Found.Add(new(@"C:\Users\me\Downloads\Unit 3 COA.pdf", DateTimeOffset.Now));
        _model.Handler = (_, _) => FakeChatModel.Chunks("Opening it.");
        _sut.BeginListening();
        await _sut.EndListeningAsync(); // SaysOpenNotepad: the transcript is "open notepad"

        Assert.Equal(["open notepad"], _pc.Did);

        var opener = new Opener(_pc, _settings, TimeProvider.System, NullLogger<Opener>.Instance);
        _pc.Did.Clear();
        Assert.NotNull(await opener.OpenAsync("Opening it.", "Open the last COA PDF.", Ct));
        // Not an app or a path, so it's searched for, newest first because of "last".
        Assert.Equal(["find coa Pdf (newest)", @"open C:\Users\me\Downloads\Unit 3 COA.pdf"], _pc.Did);

        // Not an open request, a question back, or a reply with its own marker: left alone.
        _pc.Did.Clear();
        Assert.Null(await opener.OpenAsync("Opening a focus session.", "start a focus session", Ct));
        Assert.Null(await opener.OpenAsync("Which COA file should I open?", "open coa", Ct));
        Assert.Null(await opener.OpenAsync("Opening it. [[open: Spotify]]", "open spotify please", Ct));
        Assert.Equal(["open Spotify"], _pc.Did);
    }

    [Theory]
    [InlineData("Open the last COA PDF.", "the last COA PDF")]
    [InlineData("can you please open spotify for me", "spotify")]
    [InlineData("Hey Glint, launch word.", "word")]
    [InlineData("open up my resume please", "my resume")]
    public async Task The_thing_to_open_is_taken_from_the_request(string request, string target)
    {
        var pc = new FakeComputer();
        var opener = new Opener(pc, _settings, TimeProvider.System, NullLogger<Opener>.Instance);
        await opener.OpenAsync("Opening it.", request, Ct);
        Assert.Equal([$"open {target}"], pc.Did);
    }

    [Fact]
    public async Task When_only_the_text_matches_several_files_it_asks_which_one()
    {
        _pc.Found.AddRange([
            new(@"C:\Users\me\Downloads\U3_S5_SLO2.pdf", DateTimeOffset.Now),
            new(@"C:\Users\me\Downloads\APP_Tutorial_8.docx", DateTimeOffset.Now),
            new(@"C:\Users\me\Desktop\Notes.txt", DateTimeOffset.Now)]);
        _model.Handler = (_, _) => FakeChatModel.Chunks("Opening it.", " [[find: dbms]]");
        _sut.BeginListening();
        await _sut.EndListeningAsync();

        Assert.Equal(["find dbms Any"], _pc.Did); // nothing opened
        Assert.Equal("No file is named like that, but \"U3_S5_SLO2\", \"APP_Tutorial_8\" and \"Notes\" mention it. Which one should I open?", _tts.Spoken[^1]);
    }

    [Theory]
    [InlineData(@"C:\Users\x\OneDrive\Desktop\Resume.pdf", "resume", FileKind.Pdf)]
    [InlineData("my resume", "resume", FileKind.Any)]
    [InlineData("DBMS_Unit-3 notes.docx", "dbms unit 3 notes", FileKind.Document)]
    [InlineData("C:/Users/x/Pictures/goa.JPG", "goa", FileKind.Image)]
    public void A_target_that_wont_open_becomes_a_search(string target, string words, FileKind kind) =>
        Assert.Equal(new FileQuery(words, kind), FileQuery.FromTarget(target));

    [Fact]
    public void Web_addresses_never_become_file_searches()
    {
        Assert.Null(FileQuery.FromTarget("https://example.com/a.pdf"));
        Assert.Null(FileQuery.FromTarget("www.example.com"));
        Assert.Null(FileQuery.FromTarget("the file"));
    }

    [Fact]
    public async Task Pressing_talk_mid_task_stops_it_without_listening()
    {
        _model.Handler = (r, ct) => r.Options?.JsonOutput == true ? FakeChatModel.Hang("", ct) : FakeChatModel.Chunks("On it. [[do: something long]]");
        _sut.BeginListening();
        var turn = _sut.EndListeningAsync();
        while (!_sut.IsActing) await Task.Delay(5, Ct);

        _sut.BeginListening();
        await turn;
        while (!_tts.Spoken.Contains("Okay, stopped.")) await Task.Delay(5, Ct);

        Assert.False(_sut.IsListening);
        Assert.False(_sut.IsActing);
        var conversation = (await _store.ListAsync(1, Ct)).Single();
        Assert.StartsWith("(Stopped", (await _store.GetMessagesAsync(conversation.Id, 10, Ct))[^1].Text, StringComparison.Ordinal);
    }

    private sealed class LoudMic : IMicrophone
    {
        public void Start() { }
        public Task<AudioClip> StopAsync(CancellationToken ct = default) => Task.FromResult(new AudioClip([.. Enumerable.Repeat(0.2f, 16_000)], 16_000));
        public event EventHandler<float>? LevelChanged { add { } remove { } }
    }

    private sealed class SaysOpenNotepad : ISpeechToText
    {
        public bool IsReady => true;
        public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> TranscribeAsync(AudioClip clip, CancellationToken ct = default) => Task.FromResult("open notepad");
    }

    private sealed class SpeechLog : ITextToSpeech
    {
        private readonly List<string> _spoken = [];
        public IReadOnlyList<string> Spoken { get { lock (_spoken) return [.. _spoken]; } }
        public async Task SpeakAsync(string text, CancellationToken ct = default)
        {
            lock (_spoken) _spoken.Add(text);
            await Task.Yield();
        }
    }

    private sealed class OneScreen : IScreenCapture
    {
        public Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default) => Task.FromResult<ScreenShot?>(FakeComputer.Shot);
    }

    private sealed class NoClipboard : IClipboard { public bool TrySetText(string text) => true; }
}

internal sealed class FakeComputer : IComputer
{
    public static readonly ScreenShot Shot = new(new ImagePart(new byte[] { 1 }, "image/jpeg"), 0, 0, 2000, 1000);
    public List<string> Did { get; } = [];
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> Folders { get; } = new Dictionary<string, string> { ["Documents"] = "C:/Docs" };

    public Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default) => Task.FromResult<ScreenShot?>(Shot);
    public Task ClickAsync(int x, int y, MouseButton button, int clicks, CancellationToken ct = default) => Do($"click {x},{y} {button} x{clicks}");
    public Task DragAsync(int fromX, int fromY, int toX, int toY, CancellationToken ct = default) => Do($"drag {fromX},{fromY} {toX},{toY}");
    public Task ScrollAsync(int x, int y, int notches, CancellationToken ct = default) => Do($"scroll {notches}");
    public Task TypeAsync(string text, CancellationToken ct = default) => Do($"type {text}");
    public Task PressAsync(string keys, CancellationToken ct = default) => Do($"key {keys}");
    public HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Task OpenAsync(string target, CancellationToken ct = default) =>
        Missing.Contains(target) ? throw new ComputerActionException($"there's no app called \"{target}\"") : Do($"open {target}");
    public IReadOnlyList<WindowInfo> Windows() => [new("Untitled - Notepad", "Notepad"), new("Inbox - Outlook", "OUTLOOK")];
    public List<UiElement> Elements { get; } = [];
    public List<FoundFile> Found { get; } = [];
    public List<string> Apps { get; } = ["Calculator", "Spotify", "WhatsApp"];
    public Task<IReadOnlyList<string>> InstalledAppsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([.. Apps]);
    public async Task<IReadOnlyList<FoundFile>> FindFilesAsync(FileQuery query, CancellationToken ct = default)
    {
        await Do($"find {query.Words} {query.Kind}{(query.Newest ? " (newest)" : "")}");
        return [.. Found];
    }
    public Task<IReadOnlyList<UiElement>> ElementsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<UiElement>>([.. Elements]);
    public Task FocusAsync(string title, CancellationToken ct = default) => Do($"focus {title}");
    public Task CloseAsync(string title, CancellationToken ct = default) => Do($"close {title}");
    public async Task<string> RunAsync(string command, CancellationToken ct = default) { await Do($"run {command}"); return "exit code 0"; }
    public async Task<string> DownloadAsync(Uri url, string? fileName, CancellationToken ct = default) { await Do($"download {url}"); return "C:/Downloads/a"; }
    public Task<string> ReadFileAsync(string path, CancellationToken ct = default) => Task.FromResult("contents");
    public async Task<string> WriteFileAsync(string path, string content, CancellationToken ct = default) { await Do($"write {path}"); return path; }
    public string ResolvePath(string path) => path.Contains(':', StringComparison.Ordinal) ? path : "C:/Docs/" + path;
    public bool Exists(string path) => Files.Contains(path);

    private Task Do(string what) { Did.Add(what); return Task.CompletedTask; }
}

internal sealed class FakeApproval : IActionApproval
{
    public bool Answer { get; set; }
    public List<string> Asked { get; } = [];
    public Task<bool> ConfirmAsync(string action, CancellationToken ct = default) { Asked.Add(action); return Task.FromResult(Answer); }
}
