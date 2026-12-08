using System.Text.RegularExpressions;
using Linkbase.Core;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Core.Staging;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Linkbase.Tests;

// The labels a deployment gives new records and links (Security:DefaultLabels). A default that is skipped leaves a record open
// to everyone, so each way of creating one is covered here.
[Trait("Category", "Database")]
public sealed class DefaultLabelsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly List<string> _files = [];

    private static readonly (string, string)[] Everything =
    [
        ("Fallback:Level", "internal"),
        ("Types:Project:Level", "confidential"),
        ("Types:Project:AllOf:0", "Greenleaf"),
        ("Relationships:WORKS_ON:AnyOf:0", "Design"),
    ];

    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        return factory;
    }

    private static async Task<string> NodeLabelAsync(ModelFactory factory, string id)
    {
        await using var db = factory.CreateDbContext();
        var n = await db.Nodes.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.LabelLevel, x.LabelAny, x.LabelAll }).SingleAsync();
        return $"{n.LabelLevel} | {string.Join(",", n.LabelAny)} | {string.Join(",", n.LabelAll)}";
    }

    private static async Task<string> LinkLabelAsync(ModelFactory factory, string source, string rel, string target)
    {
        await using var db = factory.CreateDbContext();
        var l = await db.NodeLinks.AsNoTracking().Where(x => x.SourceId == source && x.RelType == rel && x.TargetId == target)
            .Select(x => new { x.LabelLevel, x.LabelAny, x.LabelAll }).SingleAsync();
        return $"{l.LabelLevel} | {string.Join(",", l.LabelAny)} | {string.Join(",", l.LabelAll)}";
    }

    private static RecordRepository Records(IDbContextFactory<LinkbaseDbContext> factory) =>
        new(factory, RecordHooks.None, FieldPolicy.Unrestricted);

    private static RecordInput Project(string name) => new(name, new Dictionary<string, string?> { ["status"] = "active" });

    [Fact]
    public void The_most_specific_entry_wins_for_each_part()
    {
        var defaults = TestLabels.Configured(
            ("Fallback:Level", "public"), ("Fallback:AllOf:0", "House"),
            ("Types:Project:Level", "confidential"),
            ("Relationships:WORKS_ON:Level", "internal"),
            ("Relationships:Person.WORKS_ON.Project:AnyOf:0", "Design"));

        var project = defaults.ForType("project")!;
        var link = defaults.ForRelationship("Person", "WORKS_ON", "Project")!;

        Assert.Equal(("confidential", "House"), (project.Level, Assert.Single(project.AllOf!)));
        Assert.Equal(("internal", "Design", "House"), (link.Level, Assert.Single(link.AnyOf!), Assert.Single(link.AllOf!)));
        Assert.Null(TestLabels.Configured().ForType("Project"));
    }

    [Theory]
    [InlineData("Type:Project:Level", "internal", "isn't a setting")]
    [InlineData("Types:Project:Levl", "internal", "isn't understood")]
    [InlineData("Types:Project:AnyOf", "Design", "isn't understood")]
    [InlineData("Types:Project", "internal", "asks for nothing")]
    [InlineData("Types:Projet:Level", "internal", "a type the model doesn't have")]
    [InlineData("Relationships:WORKS_AT:Level", "internal", "a relationship the model doesn't have")]
    [InlineData("Types:Project:Level", "secret", "'secret'")]
    [InlineData("Types:Project:AnyOf:0", "Legal", "'Legal'")]
    public async Task Settings_that_are_wrong_stop_the_write_instead_of_being_ignored(string key, string value, string expected)
    {
        var factory = await ConsultancyAsync();

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(
            () => Records(factory.With(TestLabels.Configured((key, value)))).CreateAsync("Project", "new", Project("New")));

        Assert.StartsWith("The default labels are wrong, so nothing was written.", ex.Message);
        Assert.Contains(expected, ex.Message);
        await using var db = factory.CreateDbContext();
        Assert.False(await db.Nodes.AnyAsync(n => n.Id == "project:new"));
    }

    [Fact]
    public async Task A_record_and_a_link_added_by_hand_take_the_defaults()
    {
        var factory = await ConsultancyAsync();
        var records = Records(factory.With(TestLabels.Configured(Everything)));
        string person;
        await using (var db = factory.CreateDbContext())
        {
            person = await db.Nodes.Where(n => n.Type == "Person").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
        }

        const string project = "project:new";
        await records.CreateAsync("Project", "new", Project("New"));
        await records.AddLinkAsync(person, "WORKS_ON", project);

        Assert.Equal("2 | * | Greenleaf", await NodeLabelAsync(factory, project));
        Assert.Equal("1 | Design | ", await LinkLabelAsync(factory, person, "WORKS_ON", project));
    }

    [Fact]
    public async Task A_staged_import_takes_the_defaults_including_for_a_type_it_adds()
    {
        var factory = await ConsultancyAsync();
        var writes = factory.With(TestLabels.Configured(("Fallback:Level", "confidential")));
        var path = Path.Combine(Path.GetTempPath(), $"linkbase-defaults-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, "id,name\ns1,Acme\n");
        _files.Add(path);
        var batch = await new CsvImportService(writes).StageAsync(CsvImportService.Read(path, "suppliers.csv"), new CsvRecordMapping("Supplier", 0, 1, []));

        await new ImportStagingService(writes).CommitAsync(batch);

        Assert.Equal("2 | * | ", await NodeLabelAsync(factory, "supplier:s1"));
    }

    [Fact]
    public async Task Rows_copied_in_bulk_are_labelled_before_the_copy_is_committed()
    {
        var factory = await ConsultancyAsync();
        await using var db = factory.With(TestLabels.Configured(Everything)).CreateDbContext();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO import_batch (id, user_id, source, status, created_at, updated_at) VALUES (9000, 1, 'manual', 'committed', now(), now());
            INSERT INTO node (id, user_id, type, key, name, props, import_batch_id) VALUES ('project:copied', 1, 'Project', 'copied', 'Copied', '{}', 9000);
            INSERT INTO node_link (source_id, rel_type, target_id, import_batch_id)
            SELECT id, 'WORKS_ON', 'project:copied', 9000 FROM node WHERE type = 'Person' ORDER BY id LIMIT 1;
            """, connection, transaction))
        {
            await insert.ExecuteNonQueryAsync();
        }

        await db.DefaultLabels.ApplyToBatchAsync(db, connection, transaction, 9000, CancellationToken.None);
        await transaction.CommitAsync();

        Assert.Equal("2 | * | Greenleaf", await NodeLabelAsync(factory, "project:copied"));
        await using var read = factory.CreateDbContext();
        var link = await read.NodeLinks.AsNoTracking().SingleAsync(l => l.TargetId == "project:copied");
        Assert.Equal((1, "Design"), (link.LabelLevel, Assert.Single(link.LabelAny)));
    }

    [Fact]
    public async Task Someone_who_does_not_hold_a_default_label_is_told_why_nothing_was_written()
    {
        var factory = await ConsultancyAsync();
        var security = (await new LabelRepository(factory).SettingsAsync())!;
        string connectionString;
        await using (var owner = factory.CreateDbContext())
        {
            connectionString = owner.Database.GetConnectionString()!;
            await RowSecurity.EnableAsync(owner);
        }

        var guest = await ViewerDirectory.Create(security).ResolveAsync("guest");
        var viewing = new ModelFactory(connectionString, new ViewerConnectionInterceptor(new RowSecurityState(TimeProvider.System), new Fixed(guest)));

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(
            () => Records(viewing.With(TestLabels.Configured(("Types:Project:AllOf:0", "Copperfield")))).CreateAsync("Project", "new", Project("New")));

        Assert.Equal(ModelDefaultLabels.RefusedMessage, ex.Message);
    }

    private sealed class Fixed(Viewer viewer) : IViewerResolver
    {
        public ValueTask<Viewer> ResolveAsync(ModelSecurity security, CancellationToken cancellationToken = default) => ValueTask.FromResult(viewer);
    }

    // Entity Framework writes get their labels in SaveChanges. SQL that adds rows itself has to ask for them, and this is what
    // notices a new place that doesn't.
    [Fact]
    public void Every_place_that_inserts_records_or_links_in_SQL_applies_the_default_labels()
    {
        var source = Path.GetDirectoryName(RepoPaths.Resolve("src/Linkbase/Startup.cs"))!;
        var inserts = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (File: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(f => Regex.IsMatch(f.Text, @"(INSERT\s+INTO|COPY)\s+node(_link)?\s*\("))
            .ToList();

        Assert.Equal(["GenericAscentImportService.cs", "ImportStagingService.Commit.cs", "ModelLoader.cs"], inserts.Select(f => f.File).Order(StringComparer.Ordinal));
        Assert.All(inserts, f => Assert.Contains("DefaultLabels", f.Text));
    }

    public void Dispose()
    {
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }
}
