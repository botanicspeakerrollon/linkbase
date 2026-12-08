using Bunit;
using Linkbase.Components.Layout;
using Linkbase.Core;
using Linkbase.Core.History;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// What one record's page and its history show and do beyond the everyday edit: links with values, long lists, labels on
// properties, refresh notes, hotkeys, and every wording a history entry can take.
[Trait("Category", "Database")]
public sealed class RecordPageAndHistoryTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> UseAsync(string modelPath)
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, modelPath, TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<HistoryRepository>();
        Services.AddSingleton<ChangeReverter>();
        Services.AddSingleton<LabelRepository>();
        Services.AddSingleton<Linkbase.Core.Refresh.RefreshRepository>();
        return factory;
    }

    private Task<ModelFactory> ConsultancyAsync() => UseAsync(RepoPaths.Resolve("models/consultancy/model.json"));

    private IRenderedComponent<RecordPage> Page(string type, string key) =>
        RenderPage<RecordPage>(p => p.Add(x => x.Type, type).Add(x => x.Key, key));

    private static async Task AddSetAsync(ModelFactory factory, DateTimeOffset when, Justification why, params Change[] changes)
    {
        await using var db = factory.CreateDbContext();
        why.CreatedAt = when;
        var set = new ChangeSet { Justification = why, ChangeCount = changes.Length, CreatedAt = when };
        db.Add(set);
        foreach (var change in changes)
        {
            change.ChangeSet = set;
            db.Add(change);
        }

        await db.SaveChangesAsync();
    }

    private static Change About(ChangeEntityKind kind, ChangeOp op, string entity, string? field = null, string? old = null, string? now = null, string? rel = null, string? related = null) =>
        new() { EntityKind = kind, Op = op, EntityId = entity, FieldKey = field, OldValue = old, NewValue = now, RelType = rel, RelatedId = related };

    [Fact]
    public async Task Every_kind_of_history_entry_is_said_in_words_with_where_it_came_from()
    {
        var factory = await ConsultancyAsync();
        const string record = "project:pr2";
        var now = DateTimeOffset.UtcNow;
        await AddSetAsync(factory, now.AddMinutes(-1),
            new Justification { Kind = JustificationKind.Import, SourceId = "https://example.invalid/notes", SourceKind = "Internet", SourceComment = "a made-up page", Actor = "robin.example" },
            About(ChangeEntityKind.Node, ChangeOp.Delete, record),
            About(ChangeEntityKind.Node, ChangeOp.Update, record, "status", "", new string('y', 100)));
        await AddSetAsync(factory, now.AddMinutes(-2),
            new Justification { Kind = JustificationKind.Derived, SourceId = "TICKET-7", Note = "Worked out" },
            About(ChangeEntityKind.Link, ChangeOp.Update, record, "role", "Lead", "Helper", "FOR", "client:c1"),
            About(ChangeEntityKind.Link, ChangeOp.Delete, "person:p1", rel: "WORKS_ON", related: record));
        await AddSetAsync(factory, now.AddMinutes(-3),
            new Justification { Kind = JustificationKind.Correction, SourceKind = "Meeting" },
            About(ChangeEntityKind.Label, ChangeOp.Delete, record),
            About(ChangeEntityKind.Label, ChangeOp.Update, record, "level", "public", "internal"),
            About(ChangeEntityKind.Label, ChangeOp.Update, record, "level", null, "internal", "FOR", "client:c1"),
            About(ChangeEntityKind.PropertyLabel, ChangeOp.Update, record, "budget", null, "internal"),
            About(ChangeEntityKind.ExternalRef, ChangeOp.Delete, record, "made-up-source", "X-12"));

        var cut = RenderPage<RecordHistory>(p => p.Add(x => x.RecordId, record));

        Sees(cut, "Import");
        Sees(cut, "Derived");
        Sees(cut, "Correction");
        Sees(cut, "by robin.example");
        Sees(cut, "(a made-up page)");
        Sees(cut, "Internet: ");
        Sees(cut, "TICKET-7");
        Sees(cut, "Meeting");
        Sees(cut, "Deleted.");
        Sees(cut, $"Status: (empty) → {new string('y', 80)}…");
        Sees(cut, "Role: Lead → Helper");
        Sees(cut, "Unlinked: ");
        Sees(cut, "It had a security label.");
        Sees(cut, "level: public → internal");
        Sees(cut, "Label on Budget: (empty) → internal");
        Sees(cut, "Removed the made-up-source id X-12.");
        Assert.Contains("href=\"https://example.invalid/notes\"", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Older_history_is_shown_on_request()
    {
        var factory = await ConsultancyAsync();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i <= HistoryRepository.PageSize; i++)
        {
            await AddSetAsync(factory, now.AddMinutes(-i), new Justification { Kind = JustificationKind.Correction, Note = $"Entry number {i}." },
                About(ChangeEntityKind.Node, ChangeOp.Update, "project:pr3", "status", "a", "b"));
        }

        var cut = RenderPage<RecordHistory>(p => p.Add(x => x.RecordId, "project:pr3"));
        Sees(cut, "Entry number 0.");
        DoesNotSee(cut, $"Entry number {HistoryRepository.PageSize}.");

        Press(cut, "Show older");

        Sees(cut, $"Entry number {HistoryRepository.PageSize}.");
        Assert.False(HasControl(cut, "Show older"));
    }

    [Fact]
    public async Task A_revert_can_be_declined_and_is_refused_once_the_value_has_moved_on()
    {
        await ConsultancyAsync();
        var records = Services.GetRequiredService<RecordRepository>();
        var team = await records.CreateAsync("Team", null, new RecordInput("Made-up team", new Dictionary<string, string?> { ["floor"] = "1" }), new ChangeReason("Started"));
        await records.UpdateAsync($"team:{team}", new RecordInput("Made-up team", new Dictionary<string, string?> { ["floor"] = "2" }), new ChangeReason("Moved up"));
        var cut = RenderPage<RecordHistory>(p => p.Add(x => x.RecordId, $"team:{team}"));

        Press(cut, "Revert");
        Press(Dialogs, "Cancel");

        await records.UpdateAsync($"team:{team}", new RecordInput("Made-up team", new Dictionary<string, string?> { ["floor"] = "3" }), new ChangeReason("Moved again"));
        Press(cut, "Revert");
        Press(Dialogs, "Revert");
        WaitUntil(() => Snackbar.ShownSnackbars.Any(), "a word on why nothing was reverted");

        Assert.Equal("3", (await records.GetAsync("Team", team))!.Values["floor"]);
    }

    [Fact]
    public async Task A_links_values_are_edited_from_the_page_and_long_lists_say_how_many_more_there_are()
    {
        await ConsultancyAsync();
        var records = Services.GetRequiredService<RecordRepository>();
        var key = await records.CreateAsync("Project", null, new RecordInput("Invented project", new Dictionary<string, string?> { ["status"] = "active" }));
        for (var i = 0; i < RecordRepository.LinksShown + 2; i++)
        {
            var person = await records.CreateAsync("Person", null, TestModels.Person($"Invented Helper{i:00}"));
            await records.AddLinkAsync($"person:{person}", "WORKS_ON", $"project:{key}", new Dictionary<string, string?> { ["role"] = "Helper" });
        }

        var cut = Page("Project", key);

        Sees(cut, $"The first {RecordRepository.LinksShown} of {RecordRepository.LinksShown + 2}. Explore shows the rest.");
        ClickFresh(cut, () => cut.Find("button[aria-label='Edit the link to Invented Helper00']"));
        Sees(Dialogs, "Edit the link to Invented Helper00");
        Press(Dialogs, "Cancel");

        ClickFresh(cut, () => cut.Find("button[aria-label='Edit the link to Invented Helper00']"));
        Dialogs.WaitForAssertion(() => Assert.NotEmpty(Dialogs.FindAll(".mud-dialog input")));
        Press(Dialogs, "Save");
        Told("Saved.");
    }

    [Fact]
    public async Task A_value_the_model_no_longer_defines_is_still_shown_and_a_record_with_links_is_not_deleted()
    {
        var factory = await ConsultancyAsync();
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("""UPDATE node SET props = props || jsonb_build_object('old_code', 'OLD-42') WHERE id = 'project:pr2'""");
        }

        var cut = Page("Project", "pr2");
        Sees(cut, "Old code");
        Sees(cut, "OLD-42");

        // Declining the question keeps it, and agreeing is refused because it still has links.
        Press(cut, "Delete");
        Press(Dialogs, "Cancel");
        Press(cut, "Delete");
        Press(Dialogs, "Delete");
        Told("link(s). Remove them first.");
    }

    [Fact]
    public async Task Where_no_history_is_kept_deleting_asks_a_plain_question()
    {
        var factory = await ConsultancyAsync();
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE model_setting SET record_history = false");
        }

        var records = Services.GetRequiredService<RecordRepository>();
        var key = await records.CreateAsync("Team", null, new RecordInput("Short lived", new Dictionary<string, string?>()));
        var cut = Page("Team", key);

        Press(cut, "Delete");
        Sees(Dialogs, "This can't be undone.");
        Press(Dialogs, "Delete");

        Told("Short lived deleted.");
        NavigatedTo("/data/Team");
    }

    [Fact]
    public async Task A_propertys_own_label_is_named_in_the_models_words()
    {
        await ConsultancyAsync();
        var labels = Services.GetRequiredService<LabelRepository>();
        await labels.EditPropertyAsync("project:pr2", "budget",
            new LabelEdit("confidential", new SetEdit(SetEditMode.Replace, ["Design"]), new SetEdit(SetEditMode.Replace, ["Greenleaf"])), new ChangeReason("Commercial"));

        var cut = Page("Project", "pr2");

        Sees(cut, "Budget has its own label (Sensitivity: confidential · Practice: Design · NDA: Greenleaf). Change it");
        ClickFresh(cut, () => cut.Find("button[aria-label^='Budget has its own label']"));
        Sees(Dialogs, "Who can see Budget");
        Press(Dialogs, "Cancel");
    }

    [Fact]
    public async Task The_w_and_u_keys_watch_the_record_and_start_an_upload()
    {
        await ConsultancyAsync();
        var cut = Page("Project", "pr2");
        Sees(cut, "Watch");
        var keys = cut.FindComponent<PageHotkeys>().Instance;

        await cut.InvokeAsync(() => keys.OnHotkey("w"));
        Told("Watching");
        Sees(cut, "Unwatch");
        await cut.InvokeAsync(() => keys.OnHotkey("u"));
    }

    [Fact]
    public async Task A_database_without_the_watch_tables_offers_no_watch()
    {
        var factory = await ConsultancyAsync();
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE watch CASCADE");
        }

        var cut = Page("Project", "pr2");

        Sees(cut, "Edit");
        Assert.Empty(cut.FindAll(".watch-toggle"));
    }

    [Fact]
    public async Task A_refreshed_value_says_when_checks_are_stopped_or_skipped_and_how_long_ago()
    {
        var folder = Directory.CreateTempSubdirectory("record-refresh").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "svc.csv"), "id\ns1\ns2\ns3\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "model.json"), """
            { "name": "T",
              "types": [ { "name": "Svc", "source": { "file": "svc.csv", "key": "id", "name": "id" },
                "fields": [ { "key": "is_running", "type": "boolean", "refresh": {
                    "source": "apm", "request": "health", "with": { "id": "{key}" }, "every": "1m" } } ] } ] }
            """);
        var factory = await UseAsync(Path.Combine(folder, "model.json"));
        var now = DateTimeOffset.UtcNow;
        await using (var db = factory.CreateDbContext())
        {
            var ids = await db.Nodes.OrderBy(n => n.Key).Select(n => n.Id).ToListAsync();
            db.RefreshStates.Add(new RefreshState { NodeId = ids[0], FieldKey = "is_running", NextDueAt = now, LastCheckedAt = now.AddHours(-3), Status = RefreshStatus.Blocked, Detail = "the sign-in was refused" });
            db.RefreshStates.Add(new RefreshState { NodeId = ids[1], FieldKey = "is_running", NextDueAt = now, LastCheckedAt = now.AddDays(-4), Status = RefreshStatus.Skipped, Detail = "no answer for it" });
            db.RefreshStates.Add(new RefreshState { NodeId = ids[2], FieldKey = "is_running", NextDueAt = now, LastCheckedAt = now, Status = RefreshStatus.Ok });
            await db.SaveChangesAsync();
        }

        Sees(Page("Svc", "s1"), "checked 3 h ago; checks are stopped (the sign-in was refused)");
        Sees(Page("Svc", "s2"), "checked 4 days ago; skipped (no answer for it)");
        Sees(Page("Svc", "s3"), "checked just now");
    }
}
