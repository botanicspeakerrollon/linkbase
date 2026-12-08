using System.Text.Json;
using Linkbase.Core.Refresh;
using Linkbase.Data;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// The http-json kind read through a replay source, which runs the same templates, response path and checks as a real call
// and only differs in where the answer comes from. (INT-7)
public sealed class HttpJsonSourceKindTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"replay-{Guid.NewGuid():N}.csv");

    public void Dispose() => File.Delete(_file);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static string Quote(string json) => "\"" + json.Replace("\"", "\"\"") + "\"";

    // The requests these tests ask, as an installation would list them under the source.
    private static readonly Dictionary<string, string?> Requests = new()
    {
        ["up:Path"] = "/h/{id}",
        ["up:Value"] = "$.status",
        ["up:Map:up"] = "true",
        ["up:Map:down"] = "false",
        ["region:Path"] = "/h/{id}/{region}",
        ["region:Value"] = "$.status",
        ["r:Path"] = "/h/{id}",
        ["r:Value"] = "$.r",
        ["bounded:Path"] = "/h/{id}",
        ["bounded:Value"] = "$.r",
        ["bounded:Min"] = "0",
        ["bounded:Max"] = "5",
        ["only:Path"] = "/h/{id}",
        ["only:Value"] = "$.r",
        ["only:Require"] = "unique",
    };

    private (HttpJsonSourceKind Kind, RefreshSource Source, Clock Clock) Build(params (double At, string Path, string Body)[] rows)
    {
        File.WriteAllText(_file, "at_seconds,path,body\n" + string.Join("\n", rows.Select(r => $"{r.At},{r.Path},{Quote(r.Body)}")) + "\n");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:Mode"] = "replay",
            ["Refresh:Sources:apm:Replay:File"] = _file,
        }).AddInMemoryCollection(Requests.ToDictionary(r => "Refresh:Sources:apm:Requests:" + r.Key, r => r.Value)).Build();
        var sources = new RefreshSources(config);
        var clock = new Clock(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var kind = new HttpJsonSourceKind(new HttpTransport(null!, sources), new ReplayTransport(clock, file => file));
        return (kind, sources.Find("apm")!, clock);
    }

    private static RefreshRequest Request(RefreshSource source, string refresh, FieldType type = FieldType.Boolean, string id = "s1", Dictionary<string, string>? values = null,
        bool multiple = false, string[]? options = null) =>
        new(new FieldDefinition { NodeTypeName = "Svc", Key = "f", Type = type, Multiple = multiple, Options = options?.ToList() }, ModelRefresh.FromJson(refresh)!, source, id, "key1", "Name 1",
            values ?? []);

    // A field's refresh naming one of those requests, giving it the record's id.
    private static string Asks(string request) =>
        $$"""{ "source": "apm", "every": "1m", "request": "{{request}}", "with": { "id": "{id}" } }""";

    private static readonly string Up = Asks("up");

    [Fact]
    public async Task A_mapped_word_becomes_the_fields_value()
    {
        var (kind, source, _) = Build((0, "/h/s1", """{"status":"up"}"""));
        var answer = await kind.FetchAsync(Request(source, Up), default);
        Assert.Equal(RefreshAnswerKind.Value, answer.Kind);
        Assert.True(answer.Value!.GetValue<bool>());
    }

    [Fact]
    public async Task A_word_the_map_does_not_list_is_a_permanent_failure_that_does_not_repeat_the_body()
    {
        var (kind, source, _) = Build((0, "/h/s1", """{"status":"degraded"}"""));
        var answer = await kind.FetchAsync(Request(source, Up), default);
        Assert.Equal(RefreshAnswerKind.Permanent, answer.Kind);
        Assert.Contains("degraded", answer.Detail);
    }

    [Fact]
    public async Task A_path_with_no_row_is_a_404_and_permanent()
    {
        var (kind, source, _) = Build((0, "/h/other", """{"status":"up"}"""));
        var answer = await kind.FetchAsync(Request(source, Up), default);
        Assert.Equal(RefreshAnswerKind.Permanent, answer.Kind);
        Assert.Contains("404", answer.Detail);
    }

    [Fact]
    public async Task The_script_moves_on_with_the_clock_and_loops_at_its_end()
    {
        var (kind, source, clock) = Build((0, "/h/s1", """{"status":"up"}"""), (30, "/h/s1", """{"status":"down"}"""));
        var request = Request(source, Up);
        Assert.True((await kind.FetchAsync(request, default)).Value!.GetValue<bool>());
        clock.Now = clock.Now.AddSeconds(31);
        Assert.False((await kind.FetchAsync(request, default)).Value!.GetValue<bool>());
        clock.Now = clock.Now.AddSeconds(10); // 41 s into a 40 s loop (last row at 30, plus 10): back to the start
        Assert.True((await kind.FetchAsync(request, default)).Value!.GetValue<bool>());
    }

    [Fact]
    public async Task A_missing_value_for_a_token_skips_the_record()
    {
        var (kind, source, _) = Build((0, "/h/s1", "{}"));
        var refresh = """{ "source": "apm", "every": "1m", "request": "region", "with": { "id": "{id}", "region": "{region}" } }""";
        var answer = await kind.FetchAsync(Request(source, refresh), default);
        Assert.Equal(RefreshAnswerKind.Skipped, answer.Kind);
        Assert.Contains("region", answer.Detail);
    }

    [Fact]
    public async Task A_value_in_a_path_is_url_encoded_so_it_cannot_add_a_segment()
    {
        var (kind, source, _) = Build((0, "/h/a%2Fb%3Fc", """{"status":"up"}"""));
        var answer = await kind.FetchAsync(Request(source, Up, id: "a/b?c"), default);
        Assert.Equal(RefreshAnswerKind.Value, answer.Kind);
    }

    [Theory]
    [InlineData("""{"r":4.50}""", FieldType.Number, "4.5", RefreshAnswerKind.Value)]
    [InlineData("""{"r":"4"}""", FieldType.Number, "4", RefreshAnswerKind.Value)]
    [InlineData("""{"r":"high"}""", FieldType.Number, null, RefreshAnswerKind.Permanent)]
    [InlineData("""{"r":"2026-11-06T10:00:00Z"}""", FieldType.Date, "2026-11-06", RefreshAnswerKind.Value)]
    [InlineData("""{"r":"soon"}""", FieldType.Date, null, RefreshAnswerKind.Permanent)]
    [InlineData("""{"r":null}""", FieldType.Text, null, RefreshAnswerKind.Permanent)]
    [InlineData("""{"r":{"a":1}}""", FieldType.Text, null, RefreshAnswerKind.Permanent)]
    [InlineData("""{"r":"hello"}""", FieldType.Text, "hello", RefreshAnswerKind.Value)]
    public async Task The_answer_is_typed_for_the_field(string body, FieldType type, string? expected, RefreshAnswerKind kindExpected)
    {
        var (kind, source, _) = Build((0, "/h/s1", body));
        var answer = await kind.FetchAsync(Request(source, Asks("r"), type), default);
        Assert.Equal(kindExpected, answer.Kind);
        if (expected is not null)
        {
            Assert.Equal(expected, answer.Value!.ToJsonString().Trim('"'));
        }
    }

    [Fact]
    public async Task The_numbers_min_and_max_are_checked()
    {
        var (kind, source, _) = Build((0, "/h/s1", """{"r":7}"""));
        var answer = await kind.FetchAsync(Request(source, Asks("bounded"), FieldType.Number), default);
        Assert.Equal(RefreshAnswerKind.Permanent, answer.Kind);
        Assert.Contains("outside", answer.Detail);
    }

    [Fact]
    public async Task An_array_for_a_single_field_takes_the_first_unless_unique_is_required()
    {
        var (kind, source, _) = Build((0, "/h/s1", """{"r":["a","b"]}"""));
        var loose = Asks("r");
        var strict = Asks("only");
        Assert.Equal("a", (await kind.FetchAsync(Request(source, loose, FieldType.Text), default)).Value!.GetValue<string>());
        Assert.Equal(RefreshAnswerKind.Permanent, (await kind.FetchAsync(Request(source, strict, FieldType.Text), default)).Kind);
    }

    [Fact]
    public async Task A_choice_must_be_one_of_the_options()
    {
        var (kind, source, _) = Build((0, "/h/s1", """{"r":"amber"}"""));
        var refresh = Asks("r");
        Assert.Equal(RefreshAnswerKind.Value, (await kind.FetchAsync(Request(source, refresh, FieldType.Choice, options: ["green", "Amber"]), default)).Kind);
        Assert.Equal(RefreshAnswerKind.Permanent, (await kind.FetchAsync(Request(source, refresh, FieldType.Choice, options: ["green", "red"]), default)).Kind);
    }

    // A source of its own, with the "up" request, replaying a file.
    private static RefreshSource Replaying(string name, string file)
    {
        var options = new RefreshSourceOptions { Mode = "replay", ReplayOptions = new RefreshReplayOptions { File = file } };
        options.Requests["up"] = new RefreshRequestOptions { Path = "/h/{id}", Value = "$.status" };
        return new RefreshSource(name, options);
    }

    [Fact]
    public void A_request_the_source_does_not_list_is_a_problem_and_a_failure()
    {
        var (kind, source, _) = Build((0, "/h/s1", "{}"));

        var problem = Assert.Single(kind.Problems(source, ModelRefresh.FromJson(Asks("nope"))!));
        Assert.Contains("'nope'", problem);
    }

    [Fact]
    public void A_parameter_the_field_does_not_give_is_a_problem()
    {
        var (kind, source, _) = Build((0, "/h/s1", "{}"));

        Assert.Contains("{region}", Assert.Single(kind.Problems(source, ModelRefresh.FromJson(Asks("region"))!)));
        Assert.Empty(kind.Problems(source, ModelRefresh.FromJson(Up)!));
    }

    [Fact]
    public async Task A_replay_with_a_missing_file_is_a_transient_failure_not_an_exception()
    {
        var (kind, source, _) = Build((0, "/h/s1", "{}"));
        File.Delete(_file);
        var missing = Replaying("gone", _file + ".nope");
        var answer = await kind.FetchAsync(Request(missing, Up), default);
        Assert.Equal(RefreshAnswerKind.Transient, answer.Kind);
        Assert.Contains("replay file", answer.Detail);
    }

    [Fact]
    public async Task A_replay_file_with_the_wrong_header_is_refused()
    {
        File.WriteAllText(_file, "a,b\n1,2\n");
        var source = Replaying("bad", _file);
        var kind = new HttpJsonSourceKind(new HttpTransport(null!, new RefreshSources(new ConfigurationBuilder().Build())), new ReplayTransport(TimeProvider.System, f => f));
        var answer = await kind.FetchAsync(Request(source, Up), default);
        Assert.Equal(RefreshAnswerKind.Transient, answer.Kind);
        Assert.Contains("at_seconds", answer.Detail);
    }
}
