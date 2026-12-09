using Linkbase.Core;

namespace Linkbase.Tests;

public class JsonObjectsTests
{
    [Fact]
    public void Stored_text_that_is_an_object_is_read_as_one()
    {
        var parsed = JsonObjects.Parse("""{"city":"Bern","rating":3}""");

        Assert.Equal(["city", "rating"], parsed.Select(p => p.Key));
        Assert.Equal("Bern", (string?)parsed["city"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("7")]
    public void Anything_else_is_read_as_an_empty_object(string? json) => Assert.Empty(JsonObjects.Parse(json));
}
