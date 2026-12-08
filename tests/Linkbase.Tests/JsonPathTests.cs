using System.Text.Json;
using Linkbase.Core.Refresh;

namespace Linkbase.Tests;

public sealed class JsonPathTests
{
    private static readonly JsonElement Doc = JsonDocument.Parse("""{"status":"up","data":{"items":[{"rating":3.5},{"rating":4}]},"odd key":7}""").RootElement;

    [Theory]
    [InlineData("$.status", "\"up\"")]
    [InlineData("$.data.items[0].rating", "3.5")]
    [InlineData("$.data.items[1].rating", "4")]
    [InlineData("$['odd key']", "7")]
    [InlineData("$.data['items'][1]['rating']", "4")]
    public void A_path_finds_the_one_value(string path, string expected) =>
        Assert.Equal(expected, JsonPath.Find(Doc, path)!.Value.GetRawText());

    [Theory]
    [InlineData("$.missing")]
    [InlineData("$.data.items[5]")]
    [InlineData("$.status.deeper")]
    [InlineData("$.data[0]")]
    public void A_path_that_finds_nothing_gives_null(string path) => Assert.Null(JsonPath.Find(Doc, path));

    [Theory]
    [InlineData("status")]
    [InlineData("$.")]
    [InlineData("$..status")]
    [InlineData("$.items[*]")]
    [InlineData("$.items[0")]
    [InlineData("$[-1]")]
    [InlineData("")]
    public void A_path_with_anything_else_in_it_is_not_valid(string path)
    {
        Assert.False(JsonPath.IsValid(path));
        Assert.Throws<FormatException>(() => JsonPath.Find(Doc, path));
    }
}
