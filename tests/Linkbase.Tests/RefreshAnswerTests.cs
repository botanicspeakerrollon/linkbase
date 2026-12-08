using System.Text.Json;
using Linkbase.Core.Refresh;
using Linkbase.Data;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// What a source's answer is turned into, or why it is turned away (INT-7), beyond the cases in HttpJsonSourceKindTests. A
// replay file stands in for the source, so the same templates and checks run as for a real call.
public sealed class RefreshAnswerTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"answer-{Guid.NewGuid():N}.csv");

    public void Dispose() => File.Delete(_file);

    private async Task<RefreshAnswer> AskAsync(
        string body, FieldType type = FieldType.Text, bool multiple = false, string[]? options = null, params (string Key, string Value)[] rules)
    {
        await File.WriteAllTextAsync(_file, $"at_seconds,path,body\n0,/h,\"{body.Replace("\"", "\"\"", StringComparison.Ordinal)}\"\n");
        var settings = new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:Mode"] = "replay",
            ["Refresh:Sources:apm:Replay:File"] = _file,
            ["Refresh:Sources:apm:Requests:r:Path"] = "/h",
            ["Refresh:Sources:apm:Requests:r:Value"] = "$.r",
        };
        foreach (var (key, value) in rules)
        {
            settings["Refresh:Sources:apm:Requests:r:" + key] = value;
        }

        var sources = new RefreshSources(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        var kind = new HttpJsonSourceKind(new HttpTransport(null!, sources), new ReplayTransport(TimeProvider.System, file => file));
        var field = new FieldDefinition { NodeTypeName = "Svc", Key = "f", Type = type, Multiple = multiple, Options = options?.ToList() };
        return await kind.FetchAsync(
            new RefreshRequest(field, new ModelRefresh { Source = "apm", Request = "r" }, sources.Find("apm")!, "s1", "key1", "Name 1", new Dictionary<string, string>()),
            CancellationToken.None);
    }

    private static string Written(RefreshAnswer answer) => JsonSerializer.Serialize(answer.Value);

    [Theory]
    [InlineData("not json", FieldType.Text, "isn't JSON")]
    [InlineData("""{"other":1}""", FieldType.Text, "nothing at $.r")]
    [InlineData("""{"r":[]}""", FieldType.Text, "no value at $.r")]
    [InlineData("""{"r":{"a":1}}""", FieldType.Text, "isn't a single value")]
    [InlineData("""{"r":null}""", FieldType.Text, "answered null")]
    [InlineData("""{"r":""}""", FieldType.Text, "empty or over 2000")]
    [InlineData("""{"r":"soon"}""", FieldType.Number, "isn't a number")]
    [InlineData("""{"r":"yes"}""", FieldType.Boolean, "isn't true or false")]
    [InlineData("""{"r":"06/11/2026"}""", FieldType.Date, "isn't a date")]
    [InlineData("""{"r":"javascript:alert(1)"}""", FieldType.Image, "isn't an http or https image address")]
    public async Task An_answer_that_cant_be_the_fields_value_is_turned_away(string body, FieldType type, string says)
    {
        var answer = await AskAsync(body, type);

        Assert.Equal(RefreshAnswerKind.Permanent, answer.Kind);
        Assert.Null(answer.Value);
        Assert.Contains(says, answer.Detail);
    }

    [Theory]
    [InlineData("""{"r":"2026-11-06T10:00:00Z"}""", FieldType.Date, "\"2026-11-06\"")]
    [InlineData("""{"r":" https://img.example.test/a.png "}""", FieldType.Image, "\"https://img.example.test/a.png\"")]
    [InlineData("""{"r":3.50}""", FieldType.Number, "3.5")]
    [InlineData("""{"r":false}""", FieldType.Text, "\"false\"")]
    [InlineData("""{"r":["a","b"]}""", FieldType.List, "[\"a\",\"b\"]")]
    [InlineData("""{"r":"a"}""", FieldType.List, "[\"a\"]")]
    public async Task An_answer_is_written_as_the_field_keeps_it(string body, FieldType type, string expected)
    {
        var answer = await AskAsync(body, type);

        Assert.Equal(RefreshAnswerKind.Value, answer.Kind);
        Assert.Equal(expected, Written(answer));
    }

    [Fact]
    public async Task A_field_that_holds_many_takes_every_item_and_one_bad_item_turns_them_all_away()
    {
        Assert.Equal("[1,2]", Written(await AskAsync("""{"r":[1,2]}""", FieldType.Number, multiple: true)));
        Assert.Contains("isn't a number", (await AskAsync("""{"r":[1,"two"]}""", FieldType.Number, multiple: true)).Detail);
    }

    [Fact]
    public async Task The_requests_own_list_and_pattern_are_applied()
    {
        Assert.Equal(RefreshAnswerKind.Value, (await AskAsync("""{"r":"Green"}""", rules: ("OneOf:0", "green"))).Kind);
        Assert.Contains("isn't one of the values allowed", (await AskAsync("""{"r":"puce"}""", rules: ("OneOf:0", "green"))).Detail);
        Assert.Equal(RefreshAnswerKind.Value, (await AskAsync("""{"r":"v12"}""", rules: ("Pattern", "^v[0-9]+$"))).Kind);
        Assert.Contains("doesn't match the pattern", (await AskAsync("""{"r":"twelve"}""", rules: ("Pattern", "^v[0-9]+$"))).Detail);
    }

    [Fact]
    public async Task A_pattern_that_runs_away_is_stopped()
    {
        var answer = await AskAsync($$"""{"r":"{{new string('a', 40)}}!"}""", rules: ("Pattern", "^(a+)+$"));

        Assert.Equal(RefreshAnswerKind.Permanent, answer.Kind);
        Assert.Contains("pattern", answer.Detail);
    }

    // The detail is kept and shown, so a long answer is cut short rather than copied.
    [Fact]
    public async Task A_long_answer_is_cut_short_in_the_reason()
    {
        var answer = await AskAsync($$"""{"r":"{{new string('x', 500)}}"}""", FieldType.Number);

        Assert.True(answer.Detail!.Length < 80, answer.Detail);
        Assert.Contains("…", answer.Detail);
    }

    [Theory]
    [InlineData(0, RefreshAnswerKind.Transient, "no route")]
    [InlineData(429, RefreshAnswerKind.Transient, "answered 429")]
    [InlineData(503, RefreshAnswerKind.Transient, "answered 503")]
    [InlineData(302, RefreshAnswerKind.Permanent, "redirect")]
    [InlineData(404, RefreshAnswerKind.Permanent, "(404)")]
    [InlineData(401, RefreshAnswerKind.Permanent, "answered 401")]
    [InlineData(200, RefreshAnswerKind.Permanent, "answered 200")]
    public void A_response_that_isnt_an_answer_says_whether_to_try_again(int status, RefreshAnswerKind kind, string says)
    {
        var failure = RefreshAnswer.Failure(new TransportResponse(status, null, null, "https://apm.test/h", status == 0 ? "no route" : null));

        Assert.Equal(kind, failure!.Kind);
        Assert.Contains(says, failure.Detail);
        Assert.Equal("https://apm.test/h", failure.SourceUrl);
    }

    [Fact]
    public void A_200_with_a_body_is_read_not_failed() =>
        Assert.Null(RefreshAnswer.Failure(new TransportResponse(200, "{}", null, "https://apm.test/h", null)));
}
