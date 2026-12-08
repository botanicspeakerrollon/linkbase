using System.Text.Json;
using Linkbase.Core;
using Linkbase.Core.Cleanup;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Graph;
using Linkbase.Core.History;
using Linkbase.Core.Home;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Core.Staging;
using Linkbase.Core.Timeline;
using Linkbase.Core.Views;
using Linkbase.Core.Watching;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Tests;

// A person with few grants against every reading path. What they may not see carries a marker, and nothing they are given may
// hold it, or count what they can't see (docs/history/read-path-audit.md). A new read belongs in Everything_a_guest_can_read.
[Trait("Category", "Database")]
public sealed class RestrictedViewerTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Marker = "zzhidden";
    private readonly List<string> _files = [];

    private sealed class Who(string id) : ICurrentUserAccessor
    {
        public ValueTask<CurrentUser> GetAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(new CurrentUser(id, []));
    }

    private sealed class Fixed(Viewer viewer) : IViewerResolver
    {
        public ValueTask<Viewer> ResolveAsync(ModelSecurity security, CancellationToken cancellationToken = default) => ValueTask.FromResult(viewer);
    }

    // Owner reaches everything; the rest is what the guest's requests use.
    private sealed record World(ModelFactory Owner, ModelFactory Guest, FieldPolicy Fields, ICurrentUserAccessor User, string Project, string Person, long Batch)
    {
        public HomeRepository Home => new(Guest, TimeProvider.System, Fields, User);
        public HistoryRepository History => new(Guest, Fields);
        public TimelineRepository Timeline => new(Guest, Fields, TimeProvider.System);
        public ImportStagingService Imports => new(Guest, users: User);
        public GraphRepository Graph => new(Guest, Linkbase.Domains.RegisteredDomains.Registry, Fields);
        public RecordRepository Records => new(Guest, RecordHooks.None, Fields);
        public ModelEditor Model => new(Guest);
    }

    private async Task<World> WorldAsync()
    {
        var owner = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(owner, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var security = (await new LabelRepository(owner).SettingsAsync())!;
        var viewer = await ViewerDirectory.Create(security).ResolveAsync("guest");
        var state = new RowSecurityState(TimeProvider.System);
        var resolver = new Fixed(viewer);

        // The guest's records to look at: a public project and person.
        await using (var db = owner.CreateDbContext())
        {
            await RowSecurity.EnableAsync(db);
        }

        var guest = new ModelFactory(owner.ConnectionString, new ViewerConnectionInterceptor(state, resolver));
        string project, person;
        await using (var db = guest.CreateDbContext())
        {
            project = await db.Nodes.Where(n => n.Type == "Project").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
            person = await db.Nodes.Where(n => n.Type == "Person").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
        }

        // Someone else imports a supplier the guest can't see, from a file whose name says so, and links the person to it.
        var colleague = new Who("colleague");
        var import = new CsvImportService(owner, users: colleague);
        var secret = new LabelValue("confidential", [], []);
        await import.ImportAsync(Csv($"id,name\n{Marker}-1,{Marker} Supplies\n", $"{Marker}.csv"), new CsvRecordMapping("Supplier", 0, 1, []), secret);
        await import.ImportAsync(Csv($"person,supplier\n{person["person:".Length..]},{Marker}-1\n", $"{Marker}-links.csv"), new CsvLinkMapping("Person", 0, "BUYS_FROM", "Supplier", 1, []), secret);
        var batch = await import.StageAsync(Csv($"id,name\n{Marker}-2,{Marker} Staged\n", $"{Marker}-staged.csv"), new CsvRecordMapping("Supplier", 0, 1, []));

        // They also change the hidden record, and the budget of the public project, which is masked from the guest.
        var all = new RecordRepository(owner, RecordHooks.None, FieldPolicy.Unrestricted, colleague);
        await all.UpdateAsync($"supplier:{Marker}-1", new RecordInput($"{Marker} Supplies Ltd", new Dictionary<string, string?>()), new ChangeReason($"{Marker} rename"));
        var detail = (await all.GetAsync("Project", project["project:".Length..]))!;
        var values = detail.Values.ToDictionary(v => v.Key, v => (string?)v.Value);
        values["budget"] = "111";
        await all.UpdateAsync(project, new RecordInput(detail.Name, values), new ChangeReason("first figure"));
        values["budget"] = "222";
        await all.UpdateAsync(project, new RecordInput(detail.Name, values), new ChangeReason("second figure"));

        return new World(owner, guest, new FieldPolicy(state, resolver), new Who("guest"), project, person, batch);
    }

    private CsvFile Csv(string text, string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"linkbase-viewer-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, text);
        _files.Add(path);
        return CsvImportService.Read(path, name);
    }

    [Fact]
    public async Task Everything_a_guest_can_read_says_nothing_of_what_they_cannot_see()
    {
        var w = await WorldAsync();
        var hiddenId = $"supplier:{Marker}-1";
        var cleanup = new CleanupRepository(w.Guest, w.Fields);
        var schema = await w.Graph.SchemaAsync();
        var reads = new Dictionary<string, object?>
        {
            ["home records"] = await w.Home.RecentRecordsAsync(50),
            ["home changes"] = await w.Home.RecentChangesAsync(50),
            ["home imports"] = await w.Home.RecentImportsAsync(50),
            ["imports"] = await w.Imports.RecentAsync(50),
            ["staged batch"] = await w.Imports.GetAsync(w.Batch),
            ["staged rows"] = await w.Imports.ReviewAsync(w.Batch, null, 0, 50),
            ["record history"] = await w.History.ForRecordAsync(w.Person),
            ["hidden history"] = await w.History.ForRecordAsync(hiddenId),
            ["nearby"] = await w.History.NearbyAsync(w.Person, DateTimeOffset.UtcNow.AddDays(-1)),
            ["duplicates"] = await cleanup.DuplicatesAsync(null),
            ["unlinked"] = await cleanup.UnlinkedAsync(null),
            ["incomplete"] = await cleanup.MissingRequiredAsync(null),
            ["search"] = await w.Graph.SearchNodesAsync(Marker, null),
            ["list"] = await w.Records.ListAsync("Supplier", null, 0, 200),
            ["links"] = await w.Records.LinksAsync(w.Person),
            ["find"] = await w.Records.FindAsync("Supplier", Marker, 20),
            ["hidden record"] = await w.Records.GetAsync("Supplier", $"{Marker}-1"),
            ["neighbours"] = await w.Graph.RelationshipCountsAsync(w.Person),
            ["values"] = await w.Graph.PropertyValuesAsync("Supplier", "name", ""),
            ["matches"] = await w.Graph.MatchPropertiesAsync(null, Marker),
            ["views"] = await new SavedViewRepository(w.Guest, w.User).ListAsync(),
            ["notices"] = await new WatchRepository(w.Guest, w.User, w.Fields, TimeProvider.System).NoticesAsync(),
            ["label"] = await new LabelRepository(w.Guest).GetNodeAsync(hiddenId),
            ["types"] = schema.Connections,
            ["history table"] = await HistoryRowsAsync(w.Guest),
        };

        var leaks = reads.Where(r => JsonSerializer.Serialize(r.Value).Contains(Marker, StringComparison.OrdinalIgnoreCase)).Select(r => r.Key);

        Assert.Empty(leaks);
    }

    // The whole history table as a read that forgot to filter would see it.
    private static async Task<List<Change>> HistoryRowsAsync(ModelFactory factory)
    {
        await using var db = factory.CreateDbContext();
        return await db.Changes.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
    }

    // Someone else adds a person the guest can see, linked to the supplier they can't, in one change whose reason names it.
    private static async Task<(long Set, string Person)> PartlyHiddenChangeAsync(World w)
    {
        var all = new RecordRepository(w.Owner, RecordHooks.None, FieldPolicy.Unrestricted);
        var person = "person:buyer";
        await all.CreateAsync("Person", "buyer", TestModels.Person("Bea Buyer", [], [new NewLink("BUYS_FROM", $"supplier:{Marker}-1")]),
            new ChangeReason($"{Marker} contract"));
        return (await LastChangeAsync(w, person), person);
    }

    [Fact]
    public async Task The_database_keeps_back_history_about_what_the_guest_cannot_see()
    {
        var w = await WorldAsync();
        var (set, person) = await PartlyHiddenChangeAsync(w);
        var everything = await HistoryRowsAsync(w.Owner);

        var seen = await HistoryRowsAsync(w.Guest);

        // The owner's view has the hidden supplier's rename and the link to it, made from a person the guest can see.
        Assert.Contains(everything, c => c.EntityKind == ChangeEntityKind.Node && c.EntityId == $"supplier:{Marker}-1");
        Assert.Contains(everything, c => c.EntityKind == ChangeEntityKind.Link && c.EntityId == person && c.RelatedId == $"supplier:{Marker}-1");
        Assert.DoesNotContain(Marker, JsonSerializer.Serialize(seen));
        Assert.Equal([ChangeEntityKind.Node], seen.Where(c => c.ChangeSetId == set).Select(c => c.EntityKind));
        Assert.Contains(seen, c => c.EntityKind == ChangeEntityKind.ImportBatch);

        // Nor can the guest change or remove an entry, even one they can see.
        await using (var db = w.Guest.CreateDbContext())
        {
            Assert.Equal(0, await db.Changes.ExecuteUpdateAsync(s => s.SetProperty(c => c.OldValue, "rewritten")));
            Assert.Equal(0, await db.Changes.ExecuteDeleteAsync());
        }

        Assert.Equal(everything.Count, (await HistoryRowsAsync(w.Owner)).Count);
    }

    [Fact]
    public async Task Home_leaves_out_the_reason_of_a_change_partly_hidden_from_the_guest()
    {
        var w = await WorldAsync();
        var (set, _) = await PartlyHiddenChangeAsync(w);

        var changes = await w.Home.RecentChangesAsync(50);

        var shown = Assert.Single(changes, c => c.ChangeSetId == set);
        Assert.Equal(1, shown.Changes);
        Assert.Null(shown.Note);
    }

    [Fact]
    public async Task Reverting_a_change_partly_hidden_from_the_guest_is_refused()
    {
        var w = await WorldAsync();
        var (set, person) = await PartlyHiddenChangeAsync(w);

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => new ChangeReverter(w.Guest, w.Records, w.Fields).RevertAsync(set));

        Assert.Equal("Part of this change is about something you can't see, or something since deleted, so it can't be reverted automatically.", ex.Message);
        Assert.NotNull(await w.Records.GetAsync("Person", person["person:".Length..]));
    }

    // A deletion's entry is written after the record has gone, so the policy that keeps it from being read must not stop it
    // being written.
    [Fact]
    public async Task A_deletion_by_the_guest_is_recorded_and_then_kept_back()
    {
        var w = await WorldAsync();
        var all = new RecordRepository(w.Owner, RecordHooks.None, FieldPolicy.Unrestricted);
        await all.CreateAsync("Person", "leaver", TestModels.Person("Lee Leaver", []), new ChangeReason("hired"));

        await w.Records.DeleteAsync("person:leaver", new ChangeReason("left"));

        Assert.Contains(await HistoryRowsAsync(w.Owner), c => c.EntityId == "person:leaver" && c.Op == ChangeOp.Delete);
        Assert.DoesNotContain(await HistoryRowsAsync(w.Guest), c => c.EntityId == "person:leaver");
    }

    [Fact]
    public async Task Link_counts_cover_only_links_the_viewer_can_see()
    {
        var w = await WorldAsync();

        var model = await w.Model.OutlineAsync();
        var explore = await w.Graph.ConnectionCountsAsync();

        Assert.Equal(0, model.Relationships.Where(r => r.Rel == "BUYS_FROM").Sum(r => r.Links));
        Assert.DoesNotContain(explore, c => c.RelType == "BUYS_FROM");
    }

    [Fact]
    public async Task Home_counts_only_the_visible_part_of_a_change()
    {
        var w = await WorldAsync();

        var changes = await w.Home.RecentChangesAsync(50);

        Assert.DoesNotContain(changes, c => c.Note?.Contains(Marker, StringComparison.Ordinal) == true);
        await using var db = w.Owner.CreateDbContext();
        var hiddenSets = await db.Changes.Where(c => c.EntityId.Contains(Marker)).Select(c => c.ChangeSetId).ToListAsync();
        Assert.DoesNotContain(changes, c => hiddenSets.Contains(c.ChangeSetId));
    }

    [Fact]
    public async Task As_of_does_not_put_back_a_masked_value()
    {
        var w = await WorldAsync();
        var nodes = (await w.Graph.SubgraphAsync([w.Project])).Nodes;

        var asOf = await w.Timeline.AsOfAsync(nodes, [], DateTimeOffset.UtcNow.AddDays(-1));

        Assert.DoesNotContain(asOf.Rewound.Values.SelectMany(n => n.Properties), p => p.Key == "budget");
    }

    [Fact]
    public async Task An_import_is_only_for_the_person_who_made_it()
    {
        var w = await WorldAsync();

        await Assert.ThrowsAsync<LinkbaseValidationException>(() => w.Imports.CommitAsync(w.Batch));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => w.Imports.DiscardAsync(w.Batch));

        Assert.NotNull(await new ImportStagingService(w.Guest, users: new Who("colleague")).GetAsync(w.Batch));
    }

    [Fact]
    public async Task A_watcher_is_not_told_of_a_link_they_cannot_see()
    {
        var w = await WorldAsync();
        await using (var db = w.Owner.CreateDbContext())
        {
            var other = $"supplier:{Marker}-1";
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO watch_notification (user_id, node_id, change_event_id, ordinal, kind, op, fields, rel, other_id, created_at)
                SELECT 'guest', {w.Person}, id, 0, 'link', 'create', '', 'BUYS_FROM', {other}, now() FROM change_event ORDER BY id LIMIT 1
                """);
            Assert.Equal(1, await db.WatchNotifications.CountAsync());
        }

        var watching = new WatchRepository(w.Guest, w.User, w.Fields, TimeProvider.System);

        Assert.Equal(0, await watching.UnreadCountAsync());
        Assert.Empty(await watching.NoticesAsync());
    }

    [Fact]
    public async Task Refresh_state_and_attachments_of_a_hidden_record_are_kept_by_the_database()
    {
        var w = await WorldAsync();
        var hidden = $"supplier:{Marker}-1";
        await using (var db = w.Owner.CreateDbContext())
        {
            db.RefreshStates.Add(new RefreshState { NodeId = hidden, FieldKey = "rating", NextDueAt = DateTimeOffset.UtcNow, Detail = Marker });
            db.UploadLogs.Add(new UploadLog { NodeId = hidden, FileName = $"{Marker}.pdf", Succeeded = true });
            await db.SaveChangesAsync();
        }

        await using var guest = w.Guest.CreateDbContext();

        Assert.Empty(await guest.RefreshStates.ToListAsync());
        Assert.Empty(await guest.UploadLogs.ToListAsync());
    }

    private static async Task<long> LastChangeAsync(World w, string id)
    {
        await using var db = w.Owner.CreateDbContext();
        return await db.Changes.Where(c => c.EntityId == id).MaxAsync(c => c.ChangeSetId);
    }

    [Fact]
    public async Task Reverting_a_change_to_a_masked_value_is_refused_without_naming_it()
    {
        var w = await WorldAsync();
        var set = await LastChangeAsync(w, w.Project);

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => new ChangeReverter(w.Guest, w.Records, w.Fields).RevertAsync(set));

        Assert.Equal("This change includes a value you can't see, so you can't revert it.", ex.Message);
    }

    [Fact]
    public async Task A_deletion_is_not_undone_where_labels_would_be_lost()
    {
        var w = await WorldAsync();
        var all = new RecordRepository(w.Owner, RecordHooks.None, FieldPolicy.Unrestricted);
        await all.CreateAsync("Supplier", "gone", new RecordInput("Gone", new Dictionary<string, string?>()), new ChangeReason("added"));
        await new LabelRepository(w.Owner).EditNodesAsync(["supplier:gone"], new LabelEdit(Level: "confidential"), new ChangeReason("labelled"));
        await all.DeleteAsync("supplier:gone", new ChangeReason("not wanted"));
        var set = await LastChangeAsync(w, "supplier:gone");

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => new ChangeReverter(w.Owner, all, FieldPolicy.Unrestricted).RevertAsync(set));

        Assert.StartsWith("What was deleted had a security label", ex.Message);
    }

    [Fact]
    public async Task An_update_neither_shows_nor_changes_a_masked_value()
    {
        var w = await WorldAsync();
        var key = w.Project["project:".Length..];
        var import = new CsvImportService(w.Guest, users: w.User, fields: w.Fields);
        var mapping = new CsvRecordMapping("Project", 0, 1, [new CsvFieldMapping(2, "budget", FieldType.Number), new CsvFieldMapping(3, "status", FieldType.Choice)], UpdateExisting: true);

        var plan = await import.PlanAsync(Csv($"id,name,budget,status\n{key},Renamed,5,live\n", "guess.csv"), mapping);

        Assert.Contains(plan.Problems, p => p.StartsWith("You can't see the budget of a Project", StringComparison.Ordinal));

        // Staged by a file that names no masked field, then given one, as a file of reading text could.
        var staging = new ImportStagingService(w.Guest, users: w.User, fields: w.Fields);
        var batch = await import.StageAsync(Csv($"id,name,status\n{key},Renamed,live\n", "rename.csv"), new CsvRecordMapping("Project", 0, 1, [new CsvFieldMapping(2, "status", FieldType.Choice)], UpdateExisting: true));
        await using (var db = w.Owner.CreateDbContext())
        {
            await db.StagedItems.Where(i => i.ImportBatchId == batch).ExecuteUpdateAsync(s => s.SetProperty(i => i.Props, "{\"budget\": 5}"));
        }

        var rows = await staging.ReviewAsync(batch, null, 0, 10);
        await staging.CommitAsync(batch);

        Assert.DoesNotContain("budget", JsonSerializer.Serialize(rows));
        await using var read = w.Owner.CreateDbContext();
        var node = await read.Nodes.SingleAsync(n => n.Id == w.Project);
        Assert.Equal("Renamed", node.Name);
        Assert.Contains("222", node.Props);
    }

    [Fact]
    public async Task History_masks_a_label_the_viewer_does_not_hold()
    {
        var w = await WorldAsync();
        var labels = new LabelRepository(w.Owner);
        await labels.EditNodesAsync([w.Project], new LabelEdit(AllOf: new SetEdit(SetEditMode.Replace, ["Greenleaf"])), new ChangeReason("under NDA"));
        await labels.EditNodesAsync([w.Project], new LabelEdit(AllOf: new SetEdit(SetEditMode.Replace, [])), new ChangeReason("lifted"));

        var history = await w.History.ForRecordAsync(w.Project);

        Assert.DoesNotContain("Greenleaf", JsonSerializer.Serialize(history));
        Assert.Contains(history.SelectMany(e => e.Changes), c => c.OldValue == HistoryRepository.MaskText);
    }

    // An edit from a partial view either changes every row it affects or is refused. It never leaves a hidden record or link
    // holding a value or a name that the model no longer defines.
    [Theory]
    [InlineData("rename field")]
    [InlineData("delete field")]
    [InlineData("rename relationship")]
    [InlineData("delete relationship")]
    public async Task A_model_edit_leaves_no_hidden_row_behind(string edit)
    {
        var w = await WorldAsync();
        var project = FieldHome.OfType("Project");

        try
        {
            await (edit switch
            {
                "rename field" => w.Model.RenameFieldAsync(project, "started", "began"),
                "delete field" => w.Model.DeleteFieldAsync(project, "started", discardValues: true),
                "rename relationship" => w.Model.RenameRelationshipAsync("Person", "BUYS_FROM", "Supplier", "ORDERS_FROM"),
                _ => w.Model.DeleteRelationshipAsync("Person", "BUYS_FROM", "Supplier"),
            });
        }
        catch (LinkbaseValidationException)
        {
            // Refusing is as good as doing it all.
        }

        await using var db = w.Owner.CreateDbContext();
        var orphanedValues = await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT n.id || ' ' || k AS "Value" FROM node n, jsonb_object_keys(n.props) k
            WHERE n.type = 'Project' AND NOT EXISTS (SELECT 1 FROM field_definition f WHERE f.node_type_name = n.type AND f.key = k)
            """).ToListAsync();
        var orphanedLinks = await db.Database.SqlQuery<string>($"""
            SELECT s.type || ' ' || l.rel_type || ' ' || t.type AS "Value"
            FROM node_link l JOIN node s ON s.id = l.source_id JOIN node t ON t.id = l.target_id
            WHERE NOT EXISTS (SELECT 1 FROM link_definition d WHERE d.source_type = s.type AND d.rel_type = l.rel_type AND d.target_type = t.type)
            """).ToListAsync();

        Assert.Empty(orphanedValues);
        Assert.Empty(orphanedLinks);
    }

    [Theory]
    [InlineData("rename field")]
    [InlineData("delete field")]
    [InlineData("change type")]
    [InlineData("remove option")]
    [InlineData("require field")]
    [InlineData("add required field")]
    [InlineData("delete type")]
    [InlineData("add required relationship")]
    [InlineData("rename relationship")]
    [InlineData("limit links")]
    [InlineData("require relationship")]
    [InlineData("delete relationship")]
    [InlineData("rename link value")]
    [InlineData("set hierarchy")]
    public async Task A_model_edit_that_reaches_hidden_rows_is_refused_without_counting_them(string edit)
    {
        var w = await WorldAsync();
        var project = FieldHome.OfType("Project");
        var supplier = FieldHome.OfType("Supplier");
        var all = new ModelEditor(w.Owner);
        await all.AddFieldAsync(supplier, new FieldSpec("tier", FieldType.Choice, ["a", "b"]));
        await all.AddFieldAsync(FieldHome.OfLink("Person", "BUYS_FROM", "Supplier"), new FieldSpec("note", FieldType.Text));
        if (edit == "set hierarchy")
        {
            await all.AddFieldAsync(supplier, new FieldSpec("kind", FieldType.Choice, ["group"]), reason: null);
            await using var db = w.Owner.CreateDbContext();
            await db.Database.ExecuteSqlRawAsync("UPDATE node SET props = props || '{{\"kind\": \"group\"}}' WHERE type = 'Supplier'");
            await db.Database.ExecuteSqlRawAsync("UPDATE field_definition SET required = true WHERE node_type_name = 'Supplier' AND key = 'kind'");
            await all.AddRelationshipAsync("Supplier", "PART_OF", "Supplier");
        }

        var editor = w.Model;

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => edit switch
        {
            "rename field" => editor.RenameFieldAsync(project, "started", "began"),
            "delete field" => editor.DeleteFieldAsync(project, "started", discardValues: true),
            "change type" => editor.ChangeFieldTypeAsync(project, "started", FieldType.Text),
            "remove option" => editor.UpdateFieldAsync(supplier, new FieldSpec("tier", FieldType.Choice, ["a"])),
            "require field" => editor.UpdateFieldAsync(supplier, new FieldSpec("tier", FieldType.Choice, ["a", "b"], Required: true)),
            "add required field" => editor.AddFieldAsync(supplier, new FieldSpec("code", FieldType.Text, Required: true)),
            "delete type" => editor.DeleteTypeAsync("Supplier"),
            "add required relationship" => editor.AddRelationshipAsync("Supplier", "SUPPLIES", "Project", required: true),
            "rename relationship" => editor.RenameRelationshipAsync("Person", "BUYS_FROM", "Supplier", "ORDERS_FROM"),
            "limit links" => editor.SetRelationshipRulesAsync("Person", "BUYS_FROM", "Supplier", required: false, max: 1),
            "require relationship" => editor.SetRelationshipRulesAsync("Person", "BUYS_FROM", "Supplier", required: true, max: null),
            "delete relationship" => editor.DeleteRelationshipAsync("Person", "BUYS_FROM", "Supplier"),
            "rename link value" => editor.RenameFieldAsync(FieldHome.OfLink("Person", "BUYS_FROM", "Supplier"), "note", "remark"),
            _ => editor.SetHierarchyAsync("Supplier", new HierarchySpec("kind", "PART_OF", [new LevelSpec("group", true, [])])),
        });

        Assert.StartsWith("You can't see every ", ex.Message);
        Assert.DoesNotMatch("[0-9]", ex.Message);
        Assert.False(ex.CanDiscard);
    }

    [Fact]
    public async Task A_model_edit_is_made_when_the_editor_sees_every_row_it_reaches()
    {
        var w = await WorldAsync();

        // Every person is in the guest's view, and so is every link between a person and a team. Adding reaches no rows.
        await w.Model.RenameFieldAsync(FieldHome.OfType("Person"), "title", "job_title");
        await w.Model.RenameRelationshipAsync("Person", "MEMBER_OF", "Team", "SITS_IN");
        await w.Model.AddFieldAsync(FieldHome.OfType("Project"), new FieldSpec("code", FieldType.Text));

        await using (var db = w.Owner.CreateDbContext())
        {
            Assert.False(await db.NodeLinks.AnyAsync(l => l.RelType == "MEMBER_OF"));
            Assert.True(await db.NodeLinks.AnyAsync(l => l.RelType == "SITS_IN"));
        }

        // The edit's connection is back to the viewer's role afterwards.
        await using var guest = w.Guest.CreateDbContext();
        Assert.False(await guest.Nodes.AnyAsync(n => n.Id.Contains(Marker)));
    }

    // Hides one record's value of a field from anyone below confidential, as the lock on the record page does.
    private static async Task LockAsync(World w, string id, string key)
    {
        await using var db = w.Owner.CreateDbContext();
        db.NodePropertyLabels.Add(new NodePropertyLabel { NodeId = id, Key = key, LabelLevel = 2 });
        await db.SaveChangesAsync();
    }

    // The guest sees every person, so only the lock on one person's title stands between them and a change to it.
    [Theory]
    [InlineData("rename")]
    [InlineData("delete")]
    [InlineData("change type")]
    [InlineData("require")]
    public async Task A_model_edit_of_a_field_masked_from_the_editor_is_refused_without_quoting_it(string edit)
    {
        var w = await WorldAsync();
        await LockAsync(w, w.Person, "title");
        var person = FieldHome.OfType("Person");
        string title;
        await using (var db = w.Owner.CreateDbContext())
        {
            title = await db.Database.SqlQuery<string>($"SELECT props ->> 'title' AS \"Value\" FROM node WHERE id = {w.Person}").SingleAsync();
        }

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => edit switch
        {
            "rename" => w.Model.RenameFieldAsync(person, "title", "job_title"),
            "delete" => w.Model.DeleteFieldAsync(person, "title", discardValues: true),
            "change type" => w.Model.ChangeFieldTypeAsync(person, "title", FieldType.Number),
            _ => w.Model.UpdateFieldAsync(person, new FieldSpec("title", FieldType.Text, Required: true, Description: "Their job title, not their grade.", Group: "Role")),
        });

        Assert.DoesNotContain(title, ex.Message);
        Assert.Equal("Some of title is hidden from you, and this change affects all of it. Someone who can see it all has to make it.", ex.Message);
    }

    [Fact]
    public async Task A_renamed_field_keeps_the_lock_a_record_has_on_it()
    {
        var w = await WorldAsync();
        await LockAsync(w, w.Person, "title");

        await new ModelEditor(w.Owner).RenameFieldAsync(FieldHome.OfType("Person"), "title", "job_title");

        var record = await w.Records.GetAsync("Person", w.Person["person:".Length..]);
        Assert.Contains("job_title", record!.Masked);
        Assert.DoesNotContain(record.Values, v => v.Key == "job_title" && v.Value.Length > 0);
    }

    // The project's budget was changed from 111 to 222, and the guest sees the project but not its budget.
    [Theory]
    [InlineData("rename")]
    [InlineData("delete")]
    public async Task History_still_masks_a_value_after_its_field_is_renamed_or_deleted(string edit)
    {
        var w = await WorldAsync();
        var all = new ModelEditor(w.Owner);
        var project = FieldHome.OfType("Project");

        await (edit == "rename" ? all.RenameFieldAsync(project, "budget", "cost") : all.DeleteFieldAsync(project, "budget", discardValues: true));

        var history = Undated(await w.History.ForRecordAsync(w.Project));
        var nearby = Undated(await w.History.NearbyAsync(w.Project, DateTimeOffset.UtcNow.AddDays(-1)));
        Assert.DoesNotContain("111", history);
        Assert.DoesNotContain("222", history);
        Assert.DoesNotContain("222", nearby);
        var nodes = (await w.Graph.SubgraphAsync([w.Project])).Nodes;
        var asOf = await w.Timeline.AsOfAsync(nodes, [], DateTimeOffset.UtcNow.AddDays(-1));
        Assert.DoesNotContain("111", Undated(asOf.Rewound));
        Assert.DoesNotContain("222", Undated(asOf.Rewound));
    }

    // As JSON, without the times, whose digits could spell either value.
    private static string Undated(object value) =>
        System.Text.RegularExpressions.Regex.Replace(JsonSerializer.Serialize(value), @"\d{4}-\d\d-\d\dT[\d:.]+", "");

    // A record's name is never masked, so nothing that can be hidden may go into it.
    [Theory]
    [InlineData("field label")]
    [InlineData("record lock")]
    public async Task A_name_template_cannot_use_a_field_that_is_hidden_from_anyone(string hiddenBy)
    {
        var w = await WorldAsync();
        if (hiddenBy == "record lock")
        {
            await LockAsync(w, w.Person, "title");
        }
        else
        {
            await using var db = w.Owner.CreateDbContext();
            await db.FieldDefinitions.Where(f => f.NodeTypeName == "Person" && f.Key == "title").ExecuteUpdateAsync(s => s.SetProperty(f => f.LabelLevel, (short)2));
        }

        var editor = new ModelEditor(w.Owner);

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => editor.UpdateTypeAsync("Person", "#c2410c", "Person", "{name_first} {title}"));

        Assert.Equal("The name template uses {title}, which is hidden from some people, and a name is shown to everyone who can see the record.", ex.Message);

        // Saving how the type looks, with the template as it was, is still fine.
        await editor.UpdateTypeAsync("Person", "#000000", "Person", "{name_first} {name_last}");
    }

    [Fact]
    public async Task A_field_that_makes_up_the_name_cannot_be_locked()
    {
        var w = await WorldAsync();
        var labels = new LabelRepository(w.Owner);

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(
            () => labels.EditPropertyAsync(w.Person, "name_last", new LabelEdit(Level: "confidential"), new ChangeReason("private")));

        Assert.Equal("name_last is part of the record's name, which isn't masked, so locking it would hide nothing. Label the record instead.", ex.Message);
        Assert.True(await labels.EditPropertyAsync(w.Person, "title", new LabelEdit(Level: "confidential"), new ChangeReason("private")));

        // A lock already there can still be taken off.
        await LockAsync(w, w.Person, "name_last");
        Assert.True(await labels.EditPropertyAsync(w.Person, "name_last", new LabelEdit(Level: "public"), new ChangeReason("opened")));
    }

    // A refusal to link two records names their levels, so the field saying the level can't be hidden from anyone.
    [Theory]
    [InlineData("field label")]
    [InlineData("record lock")]
    [InlineData("lock afterwards")]
    public async Task A_hierarchy_cannot_be_by_a_field_that_is_hidden_from_anyone(string how)
    {
        var w = await WorldAsync();
        var all = new ModelEditor(w.Owner);
        await all.AddFieldAsync(FieldHome.OfType("Team"), new FieldSpec("kind", FieldType.Choice, ["division", "squad"]));
        string team;
        await using (var db = w.Owner.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE node SET props = props || '{{\"kind\": \"division\"}}' WHERE type = 'Team'");
            await db.Database.ExecuteSqlRawAsync("UPDATE field_definition SET required = true WHERE node_type_name = 'Team' AND key = 'kind'");
            if (how == "field label")
            {
                await db.Database.ExecuteSqlRawAsync("UPDATE field_definition SET label_level = 2 WHERE node_type_name = 'Team' AND key = 'kind'");
            }

            team = await db.Nodes.Where(n => n.Type == "Team").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
        }

        await all.AddRelationshipAsync("Team", "PART_OF", "Team");
        var hierarchy = new HierarchySpec("kind", "PART_OF", [new LevelSpec("division", true, []), new LevelSpec("squad", false, ["division"])]);
        if (how == "record lock")
        {
            await LockAsync(w, team, "kind");
        }

        if (how != "lock afterwards")
        {
            var refused = await Assert.ThrowsAsync<LinkbaseValidationException>(() => all.SetHierarchyAsync("Team", hierarchy));
            Assert.Equal("Kind is hidden from some people, and a hierarchy's refusals say what level records are at.", refused.Message);
            return;
        }

        await all.SetHierarchyAsync("Team", hierarchy);
        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(
            () => new LabelRepository(w.Owner).EditPropertyAsync(team, "kind", new LabelEdit(Level: "confidential"), new ChangeReason("private")));
        Assert.StartsWith("kind sets the record's level in its hierarchy", ex.Message);
    }

    public void Dispose()
    {
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }
}
