using Linkbase.Core;
using Linkbase.Core.Graph;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// A relationship's inverse name: what the other end calls it. Made-up people and teams.
public sealed class InverseRelationshipTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"linkbase-inverse-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private string Write(string json)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "model.json");
        File.WriteAllText(path, json);
        return path;
    }

    private ModelFile Read(string json) => ModelFile.Read(Write(json), Linkbase.Domains.RegisteredDomains.Registry);

    [Fact]
    public void A_model_can_name_the_inverse_of_a_relationship()
    {
        var model = Read(FieldMetadataModel.Json.Replace("\"type\": \"MEMBER_OF\"", "\"type\": \"MEMBER_OF\", \"inverse\": \"HAS_MEMBER\""));

        Assert.Equal("HAS_MEMBER", model.Relationships[0].Inverse);
        Assert.Null(model.Relationships[1].Inverse);
    }

    [Fact]
    public void A_relationship_can_read_the_same_both_ways()
    {
        var model = Read(FieldMetadataModel.Json.Replace("\"type\": \"MENTORS\"", "\"type\": \"MENTORS\", \"inverse\": \"MENTORS\""));

        Assert.Equal("MENTORS", model.Relationships[1].Inverse);
    }

    [Theory]
    [InlineData("\"type\": \"MEMBER_OF\"", "\"type\": \"MEMBER_OF\", \"inverse\": \"has member\"", "needs an inverse in capitals")]
    [InlineData("\"type\": \"MEMBER_OF\"", "\"type\": \"MEMBER_OF\", \"inverse\": \"MENTORS\"", "is also a relationship name")]
    public void An_inverse_that_makes_no_sense_is_refused(string find, string replace, string expected)
    {
        var ex = Assert.Throws<LinkbaseValidationException>(() => Read(FieldMetadataModel.Json.Replace(find, replace)));

        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Two_relationships_cant_share_an_inverse()
    {
        var json = FieldMetadataModel.Json
            .Replace("\"type\": \"MEMBER_OF\"", "\"type\": \"MEMBER_OF\", \"inverse\": \"HAS\"")
            .Replace("\"type\": \"MENTORS\"", "\"type\": \"MENTORS\", \"inverse\": \"HAS\"");

        Assert.Contains("given for more than one relationship", Assert.Throws<LinkbaseValidationException>(() => Read(json)).Message);
    }

    [Theory]
    [InlineData("WORKS_FOR", true, "EMPLOYS", "WORKS_FOR →")]
    [InlineData("WORKS_FOR", false, "EMPLOYS", "EMPLOYS →")]
    [InlineData("WORKS_FOR", false, null, "← WORKS_FOR")]
    [InlineData("WORKS_FOR", true, null, "WORKS_FOR →")]
    [InlineData("KNOWS", true, "KNOWS", "KNOWS ↔")]
    [InlineData("KNOWS", false, "KNOWS", "KNOWS ↔")]
    public void A_relationship_reads_by_its_own_name_or_its_inverse(string rel, bool outgoing, string? inverse, string expected)
    {
        Assert.Equal(expected, RelationshipNames.Text(rel, outgoing, inverse));
    }

    [Fact]
    public void A_link_option_names_itself_from_the_records_side()
    {
        Assert.Equal("EMPLOYS", new LinkOption("WORKS_FOR", false, "Person") { Inverse = "EMPLOYS" }.Name);
        Assert.Equal("WORKS_FOR", new LinkOption("WORKS_FOR", true, "Company") { Inverse = "EMPLOYS" }.Name);
        Assert.Equal("WORKS_FOR", new LinkOption("WORKS_FOR", false, "Person").Name);
    }
}

// Setting inverses from the app, on the example consultancy's model: one per relationship name, wherever the name is used.
[Trait("Category", "Database")]
public sealed class InverseRelationshipEditorTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<(ModelFactory Factory, ModelEditor Editor, RecordRepository Records)> ExampleAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        return (factory, new ModelEditor(factory), new RecordRepository(factory, RecordHooks.None, Linkbase.Core.Security.FieldPolicy.Unrestricted));
    }

    private static async Task<string?> InverseOfAsync(ModelEditor editor, string from, string rel, string to) =>
        (await editor.OutlineAsync()).Relationships.Single(r => r.From == from && r.Rel == rel && r.To == to).Inverse;

    private static Task SetAsync(ModelEditor editor, string from, string rel, string to, string? inverse) =>
        editor.SetRelationshipRulesAsync(from, rel, to, required: false, max: null, inverse: inverse);

    [Fact]
    public async Task The_other_end_of_a_link_reads_by_the_inverse_and_the_change_is_recorded()
    {
        var (factory, editor, records) = await ExampleAsync();

        await editor.SetRelationshipRulesAsync("Person", "MEMBER_OF", "Team", required: false, max: 1, inverse: "INCLUDES");

        var team = await records.GetAsync("Team", "t2");
        var group = (await records.LinksAsync(team!.Id)).Single(g => g.RelType == "MEMBER_OF");
        Assert.Equal("INCLUDES →", group.Text);
        Assert.Contains(await records.LinkOptionsAsync("Team"), o => o.Name == "INCLUDES");
        var schema = await new GraphRepository(factory, Linkbase.Domains.RegisteredDomains.Registry, Linkbase.Core.Security.FieldPolicy.Unrestricted).SchemaAsync();
        Assert.Equal("INCLUDES", schema.Inverses["MEMBER_OF"]);
        await using var db = factory.CreateDbContext();
        Assert.True(await db.Changes.AnyAsync(c => c.FieldKey == "inverse" && c.NewValue == "INCLUDES"));
    }

    [Fact]
    public async Task Every_relationship_with_a_name_shares_its_inverse()
    {
        var (_, editor, _) = await ExampleAsync();
        await editor.AddRelationshipAsync("Client", "MEMBER_OF", "Team");

        await SetAsync(editor, "Client", "MEMBER_OF", "Team", "HAS_MEMBER");
        Assert.Equal("HAS_MEMBER", await InverseOfAsync(editor, "Person", "MEMBER_OF", "Team"));

        await editor.AddRelationshipAsync("Project", "MEMBER_OF", "Team");
        Assert.Equal("HAS_MEMBER", await InverseOfAsync(editor, "Project", "MEMBER_OF", "Team"));

        await SetAsync(editor, "Client", "MEMBER_OF", "Team", null);
        Assert.Null(await InverseOfAsync(editor, "Person", "MEMBER_OF", "Team"));
    }

    [Fact]
    public async Task A_rename_takes_the_inverse_with_it_unless_the_old_name_is_still_used()
    {
        var (_, editor, _) = await ExampleAsync();
        await SetAsync(editor, "Project", "FOR", "Client", "BUYS");

        await editor.RenameRelationshipAsync("Project", "FOR", "Client", "DONE_FOR");
        Assert.Equal("BUYS", await InverseOfAsync(editor, "Project", "DONE_FOR", "Client"));

        await editor.AddRelationshipAsync("Project", "DONE_FOR", "Team");
        await editor.RenameRelationshipAsync("Project", "DONE_FOR", "Team", "RUN_BY");
        Assert.Null(await InverseOfAsync(editor, "Project", "RUN_BY", "Team"));
        Assert.Equal("BUYS", await InverseOfAsync(editor, "Project", "DONE_FOR", "Client"));
    }

    [Fact]
    public async Task A_symmetric_relationship_stays_symmetric_when_renamed()
    {
        var (_, editor, _) = await ExampleAsync();
        await editor.AddRelationshipAsync("Person", "KNOWS", "Person", inverse: "KNOWS");

        await editor.RenameRelationshipAsync("Person", "KNOWS", "Person", "PAIRS_WITH");

        Assert.Equal("PAIRS_WITH", await InverseOfAsync(editor, "Person", "PAIRS_WITH", "Person"));
    }

    [Fact]
    public async Task Refuses_names_that_would_read_alike()
    {
        var (_, editor, _) = await ExampleAsync();
        await SetAsync(editor, "Project", "FOR", "Client", "BUYS");

        await Assert.ThrowsAsync<LinkbaseValidationException>(() => SetAsync(editor, "Person", "MEMBER_OF", "Team", "lower case"));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => SetAsync(editor, "Person", "MEMBER_OF", "Team", "WORKS_ON"));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => SetAsync(editor, "Person", "MEMBER_OF", "Team", "BUYS"));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => editor.AddRelationshipAsync("Client", "BUYS", "Project"));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => editor.RenameRelationshipAsync("Person", "WORKS_ON", "Project", "BUYS"));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => editor.RenameRelationshipAsync("Project", "FOR", "Client", "BUYS"));
    }

    [Fact]
    public async Task A_loaded_model_gives_the_inverse_to_every_relationship_with_the_name()
    {
        var json = FieldMetadataModel.Json
            .Replace("\"type\": \"MEMBER_OF\"", "\"type\": \"MEMBER_OF\", \"inverse\": \"HAS_MEMBER\"")
            .Replace("\"relationships\": [", "\"relationships\": [ { \"from\": \"Team\", \"type\": \"MEMBER_OF\", \"to\": \"Team\" },");
        var folder = Directory.CreateTempSubdirectory("linkbase-inverse-").FullName;
        try
        {
            var path = Path.Combine(folder, "model.json");
            await File.WriteAllTextAsync(path, json);
            foreach (var (name, content) in FieldMetadataModel.Files)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, name), content);
            }
            var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));

            await TestModels.LoadAsync(factory, path, TextWriter.Null);

            var outline = await new ModelEditor(factory).OutlineAsync();
            var members = outline.Relationships.Where(r => r.Rel == "MEMBER_OF").ToList();
            Assert.Equal(2, members.Count);
            Assert.All(members, r => Assert.Equal("HAS_MEMBER", r.Inverse));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

// The record page, from the end a link points at.
[Trait("Category", "Database")]
public sealed class InverseRelationshipPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_record_heads_incoming_links_with_the_inverse_name()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        await new ModelEditor(factory).SetRelationshipRulesAsync("Person", "MEMBER_OF", "Team", required: false, max: 1, inverse: "HAS_MEMBER");
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);

        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Team").Add(x => x.Key, "t2"));

        Sees(cut, "HAS_MEMBER →");
        Sees(cut, "Dev Raman");
    }
}
