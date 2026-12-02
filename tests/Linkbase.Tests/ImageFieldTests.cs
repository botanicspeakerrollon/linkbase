using Bunit;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Data;
using Linkbase.Core;

namespace Linkbase.Tests;

// An image field holds an address the browser loads. Only http, https and paths on this site are accepted, and only those are
// ever put in a src.
public class ImageFieldTests : BunitContext
{
    [Theory]
    [InlineData("https://cdn.example.org/greenleaf.jpg", true)]
    [InlineData("http://example.org/a.png", true)]
    [InlineData("/img/demo/greenleaf-grocers.svg", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:image/svg+xml;base64,AAAA", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("//evil.example.org/x.png", false)]
    [InlineData("/\evil.example.org/x.png", false)]
    [InlineData("https://", false)]
    [InlineData("https://example.org/has space.png", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_safe_addresses_are_image_addresses(string? text, bool expected) =>
        Assert.Equal(expected, FieldValues.IsImageUrl(text));

    [Fact]
    public void An_address_that_is_too_long_is_refused() =>
        Assert.False(FieldValues.IsImageUrl("https://example.org/" + new string('a', FieldValues.MaxImageUrl)));

    [Fact]
    public void A_safe_address_is_drawn_as_a_picture_with_no_referrer()
    {
        var cut = Render<ImageValue>(p => p.Add(c => c.Value, "https://cdn.example.org/g.jpg").Add(c => c.Alt, "Greenleaf Grocers"));

        var image = cut.Find("img.record-image");
        Assert.Equal("https://cdn.example.org/g.jpg", image.GetAttribute("src"));
        Assert.Equal("Greenleaf Grocers", image.GetAttribute("alt"));
        Assert.Equal("no-referrer", image.GetAttribute("referrerpolicy"));
        Assert.Equal("noopener noreferrer", cut.Find("a").GetAttribute("rel"));
    }

    [Fact]
    public void An_unsafe_address_is_shown_as_text_and_never_as_a_src()
    {
        var cut = Render<ImageValue>(p => p.Add(c => c.Value, "javascript:alert(1)"));

        Assert.Empty(cut.FindAll("img"));
        Assert.Contains("javascript:alert(1)", cut.Markup, StringComparison.Ordinal);
    }
}

[Trait("Category", "Database")]
public sealed class ImageFieldDatabaseTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_example_clients_carry_a_picture_and_an_edit_must_keep_the_address_safe()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var records = new RecordRepository(factory, RecordHooks.None, Linkbase.Core.Security.FieldPolicy.Unrestricted);

        var types = await records.TypesAsync();
        Assert.Equal(FieldType.Image, types.Single(t => t.Name == "Client").Fields.Single(f => f.Key == "image").Type);
        var greenleaf = await records.GetAsync("Client", "c2");
        Assert.Equal("/img/demo/greenleaf-grocers.svg", greenleaf!.Values["image"]);

        var bad = await Assert.ThrowsAsync<LinkbaseValidationException>(() => records.CreateAsync(
            "Client", "c9", new RecordInput("Bad Co", new Dictionary<string, string?> { ["image"] = "javascript:alert(1)" }), new Linkbase.Core.History.ChangeReason("test")));
        Assert.Contains("must be an http or https address", bad.Message, StringComparison.Ordinal);

        await records.CreateAsync("Client", "c9", new RecordInput("Good Co", new Dictionary<string, string?> { ["image"] = " https://cdn.example.org/g.jpg " }), new Linkbase.Core.History.ChangeReason("test"));
        Assert.Equal("https://cdn.example.org/g.jpg", (await records.GetAsync("Client", "c9"))!.Values["image"]);
    }
}
