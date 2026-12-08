using Linkbase.Core.Models;
using Linkbase.Data;

namespace Linkbase.Tests;

// What a model file may say in a field's "refresh".
public sealed class ModelRefreshTests
{
    internal const string Good = """
        { "source": "apm", "request": "health", "with": { "id": "{key}" }, "every": "1m",
          "select": { "field": "monitored", "equals": "true" } }
        """;

    private static string Path_(string refresh, string fieldType = "boolean", string extraField = "", string typeExtras = "", string fieldProps = "")
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"refresh-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, $$"""
            {
              "name": "T",
              "types": [
                { "name": "A", {{typeExtras}} "source": { "file": "a.csv", "key": "id" },
                  "fields": [ { "key": "monitored", "type": "boolean" }, { "key": "lat", "type": "number" }, { "key": "is_running", "type": "{{fieldType}}", {{fieldProps}} "refresh": {{refresh}} }{{extraField}} ] }
              ]
            }
            """);
        return path;
    }

    private static string Problem(string refresh, string fieldType = "boolean", string extraField = "", string typeExtras = "", string fieldProps = "")
    {
        var path = Path_(refresh, fieldType, extraField, typeExtras, fieldProps);
        try
        {
            return Assert.Throws<LinkbaseValidationException>(() => ModelFile.Read(path, Linkbase.Domains.RegisteredDomains.Registry)).Message;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_good_definition_is_read_with_its_parts()
    {
        var path = Path_(Good);
        try
        {
            var refresh = ModelFile.Read(path, Linkbase.Domains.RegisteredDomains.Registry).Types[0].Fields[2].Refresh!;
            Assert.Equal(TimeSpan.FromMinutes(1), refresh.EveryTime);
            Assert.Equal("apm", refresh.Source);
            Assert.Equal("monitored", refresh.Select!.Field);
            Assert.Equal("true", refresh.Select.Value);
            Assert.Equal("health", refresh.Request);
            Assert.Equal("{key}", refresh.With!["id"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("1m", 1)]
    [InlineData("90m", 90)]
    [InlineData("6h", 360)]
    [InlineData("2d", 2880)]
    public void Every_reads_minutes_hours_and_days(string text, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), Linkbase.Core.Refresh.ModelRefresh.ParseEvery(text));

    [Theory]
    [InlineData("")]
    [InlineData("0m")]
    [InlineData("10s")]
    [InlineData("daily")]
    [InlineData("1.5h")]
    public void Every_rejects_anything_else(string text) => Assert.Null(Linkbase.Core.Refresh.ModelRefresh.ParseEvery(text));

    [Fact]
    public void A_missing_source_or_request_is_reported()
    {
        Assert.Contains("\"source\"", Problem("""{ "every": "1h", "request": "r" }"""));
        Assert.Contains("\"request\"", Problem("""{ "every": "1h", "source": "s" }"""));
    }

    // The path, the method and how an answer is read are the source's, so a model file can't carry them.
    [Theory]
    [InlineData("""{ "every": "1h", "source": "s", "request": { "path": "/x" } }""")]
    [InlineData("""{ "every": "1h", "source": "s", "request": "r", "response": { "path": "$.a" } }""")]
    [InlineData("""{ "every": "1h", "source": "s", "request": "r", "kind": "http-json" }""")]
    public void The_sources_side_in_a_model_file_is_refused(string refresh) => Assert.NotEmpty(Problem(refresh));

    [Theory]
    [InlineData("""{ "id": "{nothing}" }""", "{nothing}")]
    [InlineData("""{ "id": "{is_running}" }""", "is_running")]
    [InlineData("""{ "App Id": "{key}" }""", "App Id")]
    public void What_a_record_gives_the_request_is_checked(string with, string said) =>
        Assert.Contains(said, Problem($$"""{ "every": "1h", "source": "s", "request": "r", "with": {{with}} }"""));

    [Fact]
    public void A_window_needs_whole_days()
    {
        Assert.Contains("whole number of days", Problem("""{ "every": "6h", "window": { "from": "22:00", "to": "06:00" }, "source": "s", "request": "r" }"""));
        Assert.Contains("HH:mm", Problem("""{ "every": "1d", "window": { "from": "10pm", "to": "06:00" }, "source": "s", "request": "r" }"""));
    }

    [Fact]
    public void A_select_on_an_unknown_field_is_reported() =>
        Assert.Contains("'ghost'", Problem("""{ "every": "1m", "source": "s", "request": "r", "select": { "field": "ghost", "equals": "x" } }"""));

    [Fact]
    public void A_definition_stored_in_the_old_format_is_marked_unreadable() =>
        Assert.True(Linkbase.Core.Refresh.ModelRefresh.FromJson("""{ "source": "apm", "every": "1m", "request": { "path": "/x" } }""")!.Unreadable);

    [Fact]
    public void A_change_on_the_sources_side_changes_the_hash()
    {
        var refresh = Linkbase.Core.Refresh.ModelRefresh.FromJson(Good)!;

        Assert.NotEqual(refresh.Hash("Path=/a"), refresh.Hash("Path=/b"));
    }

    [Fact]
    public void A_refreshed_field_cannot_be_required_or_in_a_name_template()
    {
        Assert.Contains("can't be required", Problem(Good, fieldProps: "\"required\": true,"));
        Assert.Contains("name template can't use it", Problem(Good, fieldType: "text", typeExtras: "\"nameTemplate\": \"{is_running}\","));
    }
}
