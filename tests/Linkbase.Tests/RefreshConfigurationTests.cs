using Linkbase.Core.Refresh;
using Linkbase.Data;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// What is said about a refresh source that is configured wrongly (INT-7). Each problem is a sentence for whoever runs the app,
// and none may include a secret.
public sealed class RefreshConfigurationTests
{
    private const string Secret = "s3cret-value";

    private static RefreshSources Sources(params (string Key, string? Value)[] settings)
    {
        var all = new Dictionary<string, string?> { ["Keys:apm"] = Secret };
        foreach (var (key, value) in settings)
        {
            // A later setting replaces an earlier one, so a test can override the usable defaults.
            all["Refresh:Sources:apm:" + key] = value;
        }

        return new RefreshSources(new ConfigurationBuilder().AddInMemoryCollection(all).Build());
    }

    private static IReadOnlyList<string> ProblemsWith(params (string Key, string? Value)[] settings)
    {
        var sources = Sources([("BaseUrl", "https://apm.test"), .. settings]);
        return sources.Problems(sources.Find("apm")!);
    }

    [Fact]
    public void A_source_with_only_an_https_address_has_no_problems() => Assert.Empty(ProblemsWith());

    [Theory]
    [InlineData("Mode", "carrier-pigeon", "Use http or replay")]
    [InlineData("PerSecond", "0", "PerSecond")]
    [InlineData("PerSecond", "1001", "PerSecond")]
    [InlineData("Concurrency", "0", "Concurrency")]
    [InlineData("Concurrency", "101", "Concurrency")]
    [InlineData("BaseUrl", "ftp://apm.test", "needs a BaseUrl")]
    [InlineData("BaseUrl", "/relative", "needs a BaseUrl")]
    [InlineData("BaseUrl", "https://apm.test/?key=1", "needs a BaseUrl")]
    [InlineData("BaseUrl", "http://apm.test", "is plain http")]
    [InlineData("Auth:Scheme", "digest", "Use none, header, bearer, query or basic")]
    public void A_setting_that_cant_work_is_explained(string key, string value, string says) =>
        Assert.Contains(says, Assert.Single(ProblemsWith((key, value))));

    [Fact]
    public void Plain_http_is_accepted_for_a_source_that_says_it_is_on_its_own_network() =>
        Assert.Empty(ProblemsWith(("BaseUrl", "http://apm.test"), ("AllowInsecure", "true")));

    [Theory]
    [InlineData("header")]
    [InlineData("query")]
    public void Header_and_query_authentication_need_a_name_and_a_secret(string scheme)
    {
        var problems = ProblemsWith(("Auth:Scheme", scheme));

        Assert.Contains(problems, p => p.Contains("Auth:Secret has no value", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("needs Auth:Name", StringComparison.Ordinal));
        Assert.Empty(ProblemsWith(("Auth:Scheme", scheme), ("Auth:Secret", "Keys:apm"), ("Auth:Name", "X-Key")));
    }

    [Theory]
    [InlineData("bearer")]
    [InlineData("basic")]
    public void Bearer_and_basic_authentication_need_only_a_secret(string scheme)
    {
        Assert.Contains("Auth:Secret has no value", Assert.Single(ProblemsWith(("Auth:Scheme", scheme))));
        Assert.Empty(ProblemsWith(("Auth:Scheme", scheme), ("Auth:Secret", "Keys:apm")));
    }

    [Fact]
    public void No_problem_repeats_a_secret()
    {
        var problems = ProblemsWith(("Auth:Scheme", "header"), ("Auth:Secret", "Keys:apm"), ("PerSecond", "0"), ("BaseUrl", "nonsense"));

        Assert.NotEmpty(problems);
        Assert.DoesNotContain(problems, p => p.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public void A_replay_needs_a_file_and_a_speed_above_zero_and_no_address()
    {
        var sources = Sources(("Mode", "replay"), ("Replay:Speed", "0"));
        var problems = sources.Problems(sources.Find("apm")!);

        Assert.Contains(problems, p => p.Contains("no Replay:File", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Replay:Speed", StringComparison.Ordinal));
        Assert.True(sources.Find("apm")!.IsReplay);
        var good = Sources(("Mode", "REPLAY"), ("Replay:File", "script.csv"));
        Assert.Empty(good.Problems(good.Find("apm")!));
    }

    private static RefreshSources WithRequest(params (string Key, string? Value)[] request) =>
        Sources([("BaseUrl", "https://apm.test"), .. request.Select(r => ("Requests:health:" + r.Key, r.Value))]);

    private static readonly ModelRefresh Health = new() { Source = "apm", Request = "health", Every = "1m" };

    private static IReadOnlyList<string> RequestProblems(params (string Key, string? Value)[] request)
    {
        var sources = WithRequest(request);
        return sources.Problems(Health, [new HttpJsonSourceKind(null!, null!)]);
    }

    [Fact]
    public void A_request_with_a_path_and_a_value_is_fine() =>
        Assert.Empty(RequestProblems(("Path", "/v1"), ("Value", "$.status")));

    [Fact]
    public void A_placeholder_the_field_gives_no_value_for_is_named() =>
        Assert.Contains("needs {id}", Assert.Single(RequestProblems(("Path", "/v1/{id}"), ("Value", "$.status"))));

    [Theory]
    [InlineData("Method", "DELETE", "isn't GET or POST")]
    [InlineData("Pattern", "(", "isn't a valid regular expression")]
    [InlineData("Require", "first", "isn't unique")]
    [InlineData("Min", "lots", "Min isn't a number")]
    [InlineData("Max", "few", "Max isn't a number")]
    public void A_request_setting_that_cant_work_is_explained(string key, string value, string says) =>
        Assert.Contains(says, Assert.Single(RequestProblems(("Path", "/v1"), ("Value", "$.status"), (key, value))));

    [Fact]
    public void A_request_needs_a_path_and_somewhere_to_read_the_value()
    {
        var problems = RequestProblems(("Method", "GET"), ("Body", "{}"), ("Min", "5"), ("Max", "1"));

        Assert.Contains(problems, p => p.Contains("needs a Path", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("needs a Value", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("which only a POST sends", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Min that is more than its Max", StringComparison.Ordinal));
    }

    [Fact]
    public void A_definition_that_cant_be_read_or_names_no_configured_source_says_so()
    {
        var sources = Sources(("BaseUrl", "https://apm.test"));

        Assert.Contains("can't be read", Assert.Single(sources.Problems(ModelRefresh.FromJson("{ not json")!, [])));
        Assert.Contains("isn't configured", Assert.Single(sources.Problems(new ModelRefresh { Source = "other" }, [])));
        Assert.Contains("no code in this app answers to", Assert.Single(sources.Problems(Health, [])));
        Assert.Null(sources.Find(null));
        Assert.Null(sources.Request(Health));
        Assert.Null(sources.Request(new ModelRefresh { Source = "apm" }));
    }

    [Fact]
    public void A_map_to_a_value_the_field_cant_hold_is_warned_about()
    {
        var sources = WithRequest(("Path", "/v1"), ("Value", "$.status"), ("Map:up", "true"), ("Map:down", "stopped"));

        Assert.Contains("'down' to 'stopped'", Assert.Single(sources.Warnings(Health, FieldType.Boolean, null)));
        Assert.Contains("'down' to 'stopped'", Assert.Single(sources.Warnings(Health, FieldType.Choice, ["true", "false"])));
        Assert.Equal(2, sources.Warnings(Health, FieldType.Number, null).Count);
        Assert.Empty(sources.Warnings(Health, FieldType.Text, null));
        Assert.Empty(sources.Warnings(new ModelRefresh { Source = "apm", Request = "other" }, FieldType.Boolean, null));
    }

    // Records are slotted again when what decides their answer changes, so the fingerprint has to move with it.
    [Fact]
    public void The_fingerprint_changes_with_what_decides_the_answer()
    {
        var before = WithRequest(("Path", "/v1"), ("Value", "$.status")).Fingerprint(Health);

        Assert.NotEqual("", before);
        Assert.Equal(before, WithRequest(("Value", "$.status"), ("Path", "/v1")).Fingerprint(Health));
        Assert.NotEqual(before, WithRequest(("Path", "/v2"), ("Value", "$.status")).Fingerprint(Health));
        Assert.NotEqual(before, Sources(("BaseUrl", "https://apm.test"), ("Requests:health:Path", "/v1"), ("Requests:health:Value", "$.status"), ("Settings:client", "a")).Fingerprint(Health));
        Assert.Equal("", WithRequest().Fingerprint(new ModelRefresh { Source = "other" }));
    }
}
