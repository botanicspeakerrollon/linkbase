using Linkbase.Core;
using Linkbase.Core.History;
using Linkbase.Core.Records;
using Linkbase.Data;

namespace Linkbase.Tests;

// The shapes of change a revert turns away or can only partly undo. Each change set is written straight into the history, so a
// shape that the app's own edits never make can still be tried. The people are made up.
[Trait("Category", "Database")]
public sealed class ChangeReverterRefusalTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<(ModelFactory Factory, ChangeReverter Reverter)> ArrangeAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var records = new RecordRepository(factory, RecordHooks.None, Linkbase.Core.Security.FieldPolicy.Unrestricted);
        await records.CreateAsync("Person", "z1", TestModels.Person("Zoe Adams", new() { ["title"] = "Designer" }), new ChangeReason("Added"));
        await records.CreateAsync("Person", "z2", TestModels.Person("Zack Brown", new() { ["title"] = "Analyst" }), new ChangeReason("Added"));
        return (factory, new ChangeReverter(factory, records, Linkbase.Core.Security.FieldPolicy.Unrestricted));
    }

    private static Change Row(ChangeEntityKind kind, string id, ChangeOp op, string? field = null, string? oldValue = null, string? newValue = null,
        string? rel = null, string? related = null) =>
        new() { EntityKind = kind, EntityId = id, Op = op, FieldKey = field, OldValue = oldValue, NewValue = newValue, RelType = rel, RelatedId = related };

    private static async Task<long> WriteAsync(ModelFactory factory, JustificationKind kind, int? count, params Change[] changes)
    {
        await using var db = factory.CreateDbContext();
        var set = new ChangeSet
        {
            Justification = new Justification { Kind = kind, Note = "Made-up change", CreatedAt = DateTimeOffset.UtcNow },
            ChangeCount = count ?? changes.Length,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        foreach (var change in changes)
        {
            set.Justification.Note = "Made-up change";
            change.ChangeSet = set;
            db.Changes.Add(change);
        }

        if (changes.Length == 0)
        {
            db.ChangeSets.Add(set);
        }

        await db.SaveChangesAsync();
        return set.Id;
    }

    private static async Task<string> RefusedAsync(ChangeReverter reverter, long id) =>
        (await Assert.ThrowsAsync<LinkbaseValidationException>(() => reverter.RevertAsync(id))).Message;

    [Theory]
    [InlineData(JustificationKind.Derived, "follows from the change that caused it")]
    [InlineData(JustificationKind.Refresh, "the next refresh would put it back")]
    [InlineData(JustificationKind.Correction, "correction can't be reverted here")]
    public async Task Only_a_change_a_person_made_is_reverted(JustificationKind kind, string says)
    {
        var (factory, reverter) = await ArrangeAsync();
        var id = await WriteAsync(factory, kind, null, Row(ChangeEntityKind.Node, "person:z1", ChangeOp.Update, "title", "a", "b"));

        Assert.Contains(says, await RefusedAsync(reverter, id));
    }

    [Fact]
    public async Task A_change_with_parts_the_viewer_cannot_see_is_refused()
    {
        var (factory, reverter) = await ArrangeAsync();
        var id = await WriteAsync(factory, JustificationKind.Manual, 3, Row(ChangeEntityKind.Node, "person:z1", ChangeOp.Update, "title", "a", "b"));

        Assert.Contains("can't be reverted automatically", await RefusedAsync(reverter, id), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_with_nothing_in_it_or_about_the_model_cannot_be_reverted()
    {
        var (factory, reverter) = await ArrangeAsync();

        Assert.Contains("can't be reverted automatically", await RefusedAsync(reverter, await WriteAsync(factory, JustificationKind.Manual, 0)));
        Assert.Contains("can't be reverted automatically",
            await RefusedAsync(reverter, await WriteAsync(factory, JustificationKind.Manual, null, Row(ChangeEntityKind.Definition, "type:Person", ChangeOp.Update, "color", "a", "b"))));
        Assert.Contains("security label",
            await RefusedAsync(reverter, await WriteAsync(factory, JustificationKind.Manual, null, Row(ChangeEntityKind.Label, "person:z1", ChangeOp.Delete))));
    }

    [Fact]
    public async Task A_change_that_touched_several_records_is_refused_whichever_way_it_began()
    {
        var (factory, reverter) = await ArrangeAsync();
        Change Update(string id) => Row(ChangeEntityKind.Node, id, ChangeOp.Update, "title", "a", "b");
        Change Link(string from, string to, ChangeOp op = ChangeOp.Create) => Row(ChangeEntityKind.Link, from, op, rel: "WORKS_ON", related: to, newValue: "{}", oldValue: "{}");
        var many = new[]
        {
            new[] { Update("person:z1"), Update("person:z2") },
            [Update("person:z1"), Link("person:z1", "project:pr1")],
            [Update("person:z1"), Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Create, newValue: "{}")],
            [Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Create), Row(ChangeEntityKind.Node, "person:z4", ChangeOp.Delete)],
            [Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Create), Link("person:z9", "project:pr1")],
            [Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Create), Row(ChangeEntityKind.ExternalRef, "person:z3", ChangeOp.Create, "ukc")],
            [Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Delete), Row(ChangeEntityKind.Node, "person:z4", ChangeOp.Create)],
            [Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Delete), Link("person:z9", "project:pr1", ChangeOp.Delete)],
            [Row(ChangeEntityKind.Node, "person:z3", ChangeOp.Delete), Row(ChangeEntityKind.Node, "person:z4", ChangeOp.Delete)],
            [Link("person:z1", "project:pr1"), Link("person:z2", "project:pr1")],
            [Link("person:z1", "project:pr1"), Row(ChangeEntityKind.ExternalRef, "person:z1", ChangeOp.Create, "ukc")],
            [Row(ChangeEntityKind.ExternalRef, "person:z1", ChangeOp.Create, "ukc")],
        };

        foreach (var changes in many)
        {
            Assert.Contains("several", await RefusedAsync(reverter, await WriteAsync(factory, JustificationKind.Manual, null, changes)));
        }
    }

    [Fact]
    public async Task A_record_that_is_gone_or_a_type_the_model_lost_cannot_be_put_right()
    {
        var (factory, reverter) = await ArrangeAsync();

        Assert.Contains("no longer exists", await RefusedAsync(reverter,
            await WriteAsync(factory, JustificationKind.Manual, null, Row(ChangeEntityKind.Node, "person:gone", ChangeOp.Update, "title", "a", "b"))));
        Assert.Contains("already gone", await RefusedAsync(reverter,
            await WriteAsync(factory, JustificationKind.Manual, null, Row(ChangeEntityKind.Node, "person:gone", ChangeOp.Create, newValue: "{\"name\":\"Gone\",\"values\":{}}"))));
        Assert.Contains("no spaceship type any more", await RefusedAsync(reverter,
            await WriteAsync(factory, JustificationKind.Manual, null, Row(ChangeEntityKind.Node, "spaceship:s1", ChangeOp.Delete, oldValue: "{\"name\":\"Voyager\",\"values\":{}}"))));
    }

    [Fact]
    public async Task A_deleted_record_with_ids_in_other_systems_comes_back_and_says_those_did_not()
    {
        var (factory, reverter) = await ArrangeAsync();
        var id = await WriteAsync(factory, JustificationKind.Manual, null,
            Row(ChangeEntityKind.Node, "person:z7", ChangeOp.Delete, oldValue: "{\"name\":\"Zed Seven\",\"values\":{\"name_first\":\"Zed\"}}"),
            Row(ChangeEntityKind.ExternalRef, "person:z7", ChangeOp.Delete, "ukc"),
            Row(ChangeEntityKind.ExternalRef, "person:z7", ChangeOp.Delete, "ukc"));

        var notes = await reverter.RevertAsync(id);

        Assert.Equal("Its ids in other systems (ukc) weren't put back.", Assert.Single(notes));
    }

    [Fact]
    public async Task A_long_note_on_a_revert_is_clipped()
    {
        var (factory, reverter) = await ArrangeAsync();
        var id = await WriteAsync(factory, JustificationKind.Manual, null,
            Row(ChangeEntityKind.Node, "person:z1", ChangeOp.Update, "title", "Analyst", "Designer"));

        await reverter.RevertAsync(id, new string('x', 500));

        await using var db = factory.CreateDbContext();
        var note = db.Justifications.OrderByDescending(j => j.Id).Select(j => j.Note).First()!;
        Assert.StartsWith("Reverted change #", note);
        Assert.Equal("Reverted change #".Length + note["Reverted change #".Length..].IndexOf(": ", StringComparison.Ordinal) + 2 + 400, note.Length);
    }
}
