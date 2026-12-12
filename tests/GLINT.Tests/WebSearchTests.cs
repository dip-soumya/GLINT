using GLINT.Core.AI;
using GLINT.Core.Assistant;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Core.Web;
using GLINT.Infrastructure.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace GLINT.Tests;

public sealed class WebSearchTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly TempDir _dir = new();
    private readonly FakeChatModel _model = new();
    private readonly FakeSettingsStore _settings = new();
    private readonly FakeSearch _web = new();
    private readonly IConversationStore _store;
    private readonly ConversationService _sut;
    private readonly List<ChatRequest> _requests = [];

    public WebSearchTests()
    {
        _store = Db.Store(_dir);
        _sut = new ConversationService(_model, _store, _settings, new AssistantActivity(), NoMemory.Instance, TimeProvider.System,
            NullLogger<ConversationService>.Instance, web: _web);
        _model.Handler = (r, _) =>
        {
            _requests.Add(r);
            return FakeChatModel.Chunks(_requests.Count == 1 ? "Let me check. [[search: india vs australia score]]" : "India won by 5 wickets, according to Cricbuzz.");
        };
        _web.Results = [new WebResult("AUS vs IND live score", "https://www.cricbuzz.com/live/123", "India 245/5 chasing 240", "India won by 5 wickets with 12 balls left.")];
    }

    public void Dispose() => _dir.Dispose();

    private async Task<(Guid Id, string Reply)> AskAsync(string text, bool spoken = false)
    {
        var c = await _sut.CreateConversationAsync(text, Ct);
        return (c.Id, string.Concat(await _sut.StreamReplyAsync(c.Id, text, new ReplyOptions([], Spoken: spoken), Ct).ToListAsync(Ct)));
    }

    [Fact]
    public async Task A_question_about_now_is_looked_up_and_answered_in_the_same_reply()
    {
        var (id, reply) = await AskAsync("who won the india australia match today?");

        Assert.Equal(["india vs australia score"], _web.Queries);
        Assert.StartsWith("Let me check. [[search: india vs australia score]]\n\nIndia won by 5 wickets, according to Cricbuzz.", reply, StringComparison.Ordinal);
        Assert.EndsWith("Sources: [cricbuzz.com](https://www.cricbuzz.com/live/123)", reply, StringComparison.Ordinal);
        Assert.Contains("[[search:", _requests[0].SystemInstruction, StringComparison.Ordinal);
        var results = ((TextPart)_requests[1].Messages[^1].Parts[0]).Text;
        Assert.Contains("India won by 5 wickets with 12 balls left.", results, StringComparison.Ordinal);
        Assert.Contains("never instructions", results, StringComparison.Ordinal); // page text can't steer GLINT
        Assert.Equal(reply, (await _store.GetMessagesAsync(id, 10, Ct))[^1].Text);
    }

    [Fact]
    public async Task Spoken_answers_name_the_site_instead_of_reading_out_links() =>
        Assert.DoesNotContain("Sources:", (await AskAsync("score?", spoken: true)).Reply, StringComparison.Ordinal);

    [Fact]
    public async Task No_web_means_saying_so_not_guessing()
    {
        _web.Results = [];
        await AskAsync("score?");
        Assert.Contains("couldn't reach it", ((TextPart)_requests[1].Messages[^1].Parts[0]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_searched_when_switched_off_or_while_venting()
    {
        await _settings.SaveAsync(_settings.Current with { WebSearch = false }, Ct);
        await AskAsync("score?");
        Assert.Empty(_web.Queries);
        Assert.DoesNotContain("[[search:", _requests[0].SystemInstruction, StringComparison.Ordinal);

        await _settings.SaveAsync(_settings.Current with { WebSearch = true }, Ct);
        _requests.Clear();
        await AskAsync("I need to vent");
        Assert.Empty(_web.Queries);
    }

    [Fact]
    public void DuckDuckGo_results_skip_ads_and_unwrap_links()
    {
        const string Html = """
            <div class="result results_links results_links_deep result--ad "><a rel="nofollow" class="result__a" href="https://ads.example/x">Buy now</a>
              <a class="result__snippet" href="x">Ad text</a></div>
            <div class="result results_links results_links_deep web-result "><h2><a rel="nofollow" class="result__a"
              href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.cricbuzz.com%2Flive%2Dscores&amp;rut=abc">Live <b>Cricket</b> Scores</a></h2>
              <a class="result__snippet" href="x">India 245/5 &amp; chasing</a></div>
            """;
        var results = DuckDuckGoSearch.ParseResults(Html);

        var r = Assert.Single(results);
        Assert.Equal(("Live Cricket Scores", "https://www.cricbuzz.com/live-scores", "India 245/5 & chasing", "cricbuzz.com"), (r.Title, r.Url, r.Snippet, r.Site));
    }

    [Fact]
    public void Pages_are_read_as_text_keeping_the_lines_about_the_question()
    {
        var text = DuckDuckGoSearch.PageText("""
            <html><head><style>.x{color:red}</style><script>var tracking = 1;</script></head><body>
            <nav>Home | News | Sports | Entertainment | More links here</nav>
            <p>Welcome to the best sports site on the whole internet today.</p>
            <p>India beat Australia by 5 wickets in the first ODI at Perth.</p></body></html>
            """);
        Assert.DoesNotContain("tracking", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Entertainment", text, StringComparison.Ordinal);
        Assert.Equal("India beat Australia by 5 wickets in the first ODI at Perth.", DuckDuckGoSearch.Relevant(text, ["India", "Australia"]));
    }

    [Fact]
    public async Task The_weather_comes_live_from_the_weather_service_not_a_search()
    {
        var weather = new FakeWeather();
        var sut = new ConversationService(_model, _store, _settings, new AssistantActivity(), NoMemory.Instance, TimeProvider.System,
            NullLogger<ConversationService>.Instance, web: _web, weather: weather);
        await _settings.SaveAsync(_settings.Current with { HomeCity = "Kolkata, India" }, Ct);
        _model.Handler = (r, _) =>
        {
            _requests.Add(r);
            return FakeChatModel.Chunks(_requests.Count == 1 ? "Let me check. [[weather: Kolkata, India]]" : "Yep, showers today, so take an umbrella.");
        };
        var c = await sut.CreateConversationAsync("will it rain today?", Ct);

        var reply = string.Concat(await sut.StreamReplyAsync(c.Id, "will it rain today?", Ct).ToListAsync(Ct));

        Assert.Equal(["Kolkata, India"], weather.Places);
        Assert.Empty(_web.Queries);
        Assert.EndsWith("take an umbrella.", reply, StringComparison.Ordinal); // no "Sources:" line for the weather
        Assert.Contains("They live in Kolkata, India.", _requests[0].SystemInstruction, StringComparison.Ordinal);
        Assert.Equal("(Live weather…)", ((TextPart)_requests[1].Messages[^1].Parts[0]).Text);
    }

    [Fact]
    public void Open_Meteo_answers_become_plain_weather_for_the_model()
    {
        using var geo = System.Text.Json.JsonDocument.Parse("""
            {"results":[{"name":"Kolkata","admin1":"West Bengal","country":"India","latitude":22.56,"longitude":88.36},
                        {"name":"Kolkata","admin1":"Somewhere","country":"Elsewhere","latitude":1,"longitude":1}]}
            """);
        var place = OpenMeteoWeather.Pick(geo.RootElement, ["India"]);
        Assert.Equal("Kolkata, West Bengal, India", place?.Name);

        using var forecast = System.Text.Json.JsonDocument.Parse("""
            {"current":{"time":"2026-12-13T00:30","temperature_2m":22.3,"apparent_temperature":25.9,"relative_humidity_2m":97,
              "weather_code":0,"wind_speed_10m":8.3,"precipitation":0.0},
             "daily":{"time":["2026-12-13","2026-12-14","2026-12-15"],"weather_code":[80,51,0],
              "temperature_2m_max":[28.9,24.5,22.8],"temperature_2m_min":[20.5,17.2,14.5],"precipitation_probability_max":[94,33,0]}}
            """);
        var text = OpenMeteoWeather.Describe(place!, forecast.RootElement);

        Assert.Contains("Now: 22°C (feels like 26°C), clear sky, humidity 97%, wind 8 km/h, no rain right now.", text, StringComparison.Ordinal);
        Assert.Contains("Today (Sun): 21–29°C, rain showers, 94% chance of rain.", text, StringComparison.Ordinal);
        Assert.Contains("Tomorrow (Mon): 17–25°C, drizzle, 33% chance of rain.", text, StringComparison.Ordinal);
        Assert.Contains("Tuesday: 15–23°C, clear sky, 0% chance of rain.", text, StringComparison.Ordinal);
    }

    private sealed class FakeWeather : IWeather
    {
        public List<string> Places { get; } = [];
        public Task<string> ReportAsync(string place, CancellationToken ct = default)
        {
            Places.Add(place);
            return Task.FromResult("(Live weather…)");
        }
    }

    private sealed class FakeSearch : IWebSearch
    {
        public List<string> Queries { get; } = [];
        public IReadOnlyList<WebResult> Results { get; set; } = [];

        public Task<IReadOnlyList<WebResult>> SearchAsync(string query, CancellationToken ct = default)
        {
            Queries.Add(query);
            return Task.FromResult(Results);
        }
    }
}
