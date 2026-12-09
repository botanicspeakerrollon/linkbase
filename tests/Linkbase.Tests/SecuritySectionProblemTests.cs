using Linkbase.Core.Security;

namespace Linkbase.Tests;

// What is said about a security section, or a label, that could not be enforced as written (SEC-1). A model file with any of
// these is refused, so none may pass quietly.
public sealed class SecuritySectionProblemTests
{
    private static SecurityPart Part(string name, string[]? values = null, GrantSource? source = null) => new() { Name = name, Values = values, Source = source };

    private static readonly SecurityPart Level = Part("Sensitivity", ["public", "internal"]);

    private static string Problems(ModelSecurity security)
    {
        var problems = new List<string>();
        security.Validate(problems);
        return string.Join("\n", problems);
    }

    [Fact]
    public void A_sound_section_has_no_problems() =>
        Assert.Equal("", Problems(new ModelSecurity
        {
            Level = Level,
            AnyOf = Part("Practice", ["Design"]),
            Users = new Dictionary<string, UserGrants> { ["a.person"] = new() { Level = "public", AnyOf = ["Design"] } },
        }));

    [Fact]
    public void A_section_with_no_part_is_refused() => Assert.Contains("at least one of level, anyOf and allOf", Problems(new ModelSecurity()));

    [Fact]
    public void Parts_need_distinct_names_and_a_level_needs_ordered_values()
    {
        Assert.Contains("needs a name of 1 to 40", Problems(new ModelSecurity { AnyOf = Part(" Practice ") }));
        Assert.Contains("both called 'Practice'", Problems(new ModelSecurity { AnyOf = Part("Practice"), AllOf = Part("practice") }));
        Assert.Contains("listed lowest first", Problems(new ModelSecurity { Level = Part("Sensitivity") }));
        Assert.Contains("listed lowest first", Problems(new ModelSecurity { Level = Part("Sensitivity", []) }));
        Assert.Contains("the most a level can have is 50", Problems(new ModelSecurity { Level = Part("Sensitivity", Enumerable.Range(0, 51).Select(i => $"v{i}").ToArray()) }));
        Assert.Contains("lists 'low' more than once", Problems(new ModelSecurity { Level = Part("Sensitivity", ["low", "Low"]) }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a,b")]
    [InlineData("{a}")]
    [InlineData("*")]
    [InlineData(" padded ")]
    [InlineData("back\\slash")]
    [InlineData("line\nbreak")]
    public void A_value_that_could_be_misread_in_the_database_is_refused(string value) =>
        Assert.Contains("which needs 1 to 60 characters", Problems(new ModelSecurity { AnyOf = Part("Practice", [value]) }));

    private static string Source(GrantSource source) => Problems(new ModelSecurity { AnyOf = Part("Practice", source: source) });

    [Fact]
    public void A_grant_source_may_only_carry_what_its_own_kind_uses()
    {
        Assert.Contains("can't have a url, path", Source(new() { Type = GrantSourceType.Config, Url = "https://d.example.test/{user}" }));
        Assert.Contains("can't have a claim, map or provider", Source(new() { Type = GrantSourceType.Config, Claim = "groups" }));
        Assert.Contains("can only have a claim and a map", Source(new() { Type = GrantSourceType.Claims, Claim = "groups", Provider = "hr" }));
        Assert.Contains("needs a claim", Source(new() { Type = GrantSourceType.Claims }));
        Assert.Contains("isn't a usable value", Source(new() { Type = GrantSourceType.Claims, Claim = "groups", Map = new Dictionary<string, string> { ["x"] = "a,b" } }));
        Assert.Contains("can only have a provider", Source(new() { Type = GrantSourceType.Custom, Provider = "hr", Claim = "groups" }));
        Assert.Contains("needs a provider", Source(new() { Type = GrantSourceType.Custom }));
        Assert.Contains("can't have a claim, map or provider", Source(new() { Type = GrantSourceType.Api, Url = "https://d.example.test/{user}", Path = "p", Claim = "x" }));
    }

    [Theory]
    [InlineData(null, "needs a url")]
    [InlineData("http://directory.example.test/{user}", "needs to be a full https address")]
    [InlineData("ftp://directory.example.test/{user}", "needs to be a full https address")]
    [InlineData("/relative/{user}", "needs to be a full https address")]
    public void A_directory_is_asked_over_https_unless_it_is_on_this_machine(string? url, string says) =>
        Assert.Contains(says, Source(new() { Type = GrantSourceType.Api, Url = url, Path = "departments" }));

    [Fact]
    public void A_directory_needs_a_path_and_a_cache_time_that_is_not_negative()
    {
        var problems = Source(new() { Type = GrantSourceType.Api, Url = "http://localhost:5000/{user}", CacheSeconds = -1 });

        Assert.Contains("needs a path", problems);
        Assert.Contains("0 (no caching) or more", problems);
        Assert.DoesNotContain("https address", problems);
    }

    [Fact]
    public void The_users_in_a_file_have_to_hold_this_models_own_grants()
    {
        string Users(ModelSecurity parts, string id, UserGrants grants) => Problems(new ModelSecurity
        {
            Level = parts.Level,
            AnyOf = parts.AnyOf,
            AllOf = parts.AllOf,
            Users = new Dictionary<string, UserGrants> { [id] = grants },
        });
        var levelOnly = new ModelSecurity { Level = Level };
        var setOnly = new ModelSecurity { AnyOf = Part("Practice") };

        Assert.Contains("needs an id of 1 to 200", Users(levelOnly, " ", new()));
        Assert.Contains("needs an id of 1 to 200", Users(levelOnly, new string('a', 201), new()));
        Assert.Contains("isn't one of public, internal", Users(levelOnly, "a", new() { Level = "secret" }));
        Assert.Contains("has no level part", Users(setOnly, "a", new() { Level = "public" }));
        Assert.Contains("has anyOf values, but the model has no anyOf part", Users(levelOnly, "a", new() { AnyOf = ["Design"] }));
        Assert.Contains("has the allOf value 'a,b'", Users(new ModelSecurity { AllOf = Part("NDA") }, "a", new() { AllOf = ["a,b"] }));
        Assert.Contains("would never be used", Users(
            new ModelSecurity { AnyOf = Part("Practice", source: new() { Type = GrantSourceType.Claims, Claim = "groups" }) }, "a", new()));
    }

    [Fact]
    public void A_part_is_found_by_its_key()
    {
        var security = new ModelSecurity { Level = Level };

        Assert.Same(Level, security.Part(ModelSecurity.LevelKey));
        Assert.Null(security.Part(ModelSecurity.AnyOfKey));
        Assert.Null(security.Part(ModelSecurity.AllOfKey));
        Assert.Null(security.Part("other"));
        Assert.Equal(-1, security.LevelRank(null));
        Assert.Equal(-1, new ModelSecurity().LevelRank("public"));
    }
}
