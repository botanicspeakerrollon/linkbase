using Bunit;
using Linkbase.Components.Layout;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using FieldType = Linkbase.Data.FieldType;

namespace Linkbase.Tests;

// The model page where a deletion is thought better of or refused, and what it says about a type a module looks after.
[Trait("Category", "Database")]
public sealed class ModelEditorPageSecondThoughtTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private ModelFactory _factory = null!;

    private ModelEditor Editor => Services.GetRequiredService<ModelEditor>();

    private async Task<IRenderedComponent<ModelEditorPage>> OpenAsync(Func<ModelEditor, Task>? setup = null, string? sql = null)
    {
        _factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(_factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        if (sql is not null)
        {
            await SqlAsync(sql);
        }

        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(_factory);
        Services.AddSingleton<Linkbase.Core.Records.RecordRepository>();
        Services.AddSingleton<ModelEditor>();
        if (setup is not null)
        {
            await setup(Editor);
        }

        var cut = RenderPage<ModelEditorPage>();
        Sees(cut, "Person");
        return cut;
    }

    private async Task SqlAsync(string sql)
    {
        await using var db = _factory.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    // A type with what a hierarchy needs: a required choice for the level and a relationship to itself.
    private static async Task AddUnitAsync(ModelEditor editor)
    {
        await editor.AddTypeAsync("Unit");
        await editor.AddFieldAsync(FieldHome.OfType("Unit"), new FieldSpec("level", FieldType.Choice, ["top", "mid"], Required: true));
        await editor.AddRelationshipAsync("Unit", "PART_OF", "Unit");
    }

    private void Closed() => Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".mud-dialog")));

    [Fact]
    public async Task Cancelling_a_deletion_keeps_the_type_the_field_and_the_relationship()
    {
        var cut = await OpenAsync(e => e.AddTypeAsync("Supplier"));

        ClickFresh(cut, () => cut.Find("[aria-label='Delete Supplier']"));
        Sees(Dialogs, "Delete Supplier?");
        Press(Dialogs, "Cancel");
        Closed();

        ClickFresh(cut, () => cut.Find("[aria-label='Delete skills']"));
        Sees(Dialogs, "Delete skills?");
        Press(Dialogs, "Cancel");
        Closed();

        await cut.InvokeAsync(() => cut.FindComponent<PageHotkeys>().Instance.OnHotkey("r"));
        ClickFresh(cut, () => cut.Find("[aria-label^='Delete Person WORKS_ON']"));
        Sees(Dialogs, "Only works while it has no links.");
        Press(Dialogs, "Cancel");
        Closed();

        var outline = await Editor.OutlineAsync();
        Assert.Contains(outline.Types, t => t.Name == "Supplier");
        Assert.Contains(outline.Types.Single(t => t.Name == "Person").Fields, f => f.Key == "skills");
        Assert.Contains(outline.Relationships, r => r.Rel == "WORKS_ON");
    }

    [Fact]
    public async Task A_field_the_name_is_built_from_is_not_deleted()
    {
        var cut = await OpenAsync();

        ClickFresh(cut, () => cut.Find("[aria-label='Delete name_first']"));
        Press(Dialogs, "Delete");

        Told("name template uses {name_first}");
    }

    [Fact]
    public async Task A_field_deleted_elsewhere_while_the_second_question_is_open_is_reported()
    {
        var cut = await OpenAsync();
        ClickFresh(cut, () => cut.Find("[aria-label='Delete sector']"));
        Press(Dialogs, "Delete");
        Sees(Dialogs, "have a value for sector");

        await Editor.DeleteFieldAsync(FieldHome.OfType("Client"), "sector", discardValues: true);
        Press(Dialogs, "Delete anyway");

        Told("has no field called sector");
    }

    [Fact]
    public async Task A_hierarchy_saved_from_the_page_is_shown_and_can_be_removed()
    {
        var cut = await OpenAsync(async e =>
        {
            await AddUnitAsync(e);
            await e.SetHierarchyAsync("Unit", new HierarchySpec("level", "PART_OF", [new LevelSpec("top", true, []), new LevelSpec("mid", false, ["top"])]));
        });
        Sees(cut, "A tree by level");

        ClickFresh(cut, () => cut.FindAll(".mud-paper").First(p => p.TextContent.Contains("A tree by level", StringComparison.Ordinal))
            .QuerySelectorAll("button").First(b => b.TextContent.Trim() == "Hierarchy"));
        Sees(Dialogs, "Level field");
        Press(Dialogs, "Save");
        Closed();

        Press(cut, "Remove");
        Sees(Dialogs, "Remove Unit's hierarchy?");
        Press(Dialogs, "Cancel");
        Closed();
        Sees(cut, "A tree by level");

        Press(cut, "Remove");
        ClickFresh(Dialogs, () => Control(Dialogs, "Remove"));

        DoesNotSee(cut, "A tree by level");
    }

    [Fact]
    public async Task Removing_a_hierarchy_from_a_type_a_module_has_since_taken_over_is_refused()
    {
        var cut = await OpenAsync(async e =>
        {
            await AddUnitAsync(e);
            await e.SetHierarchyAsync("Unit", new HierarchySpec("level", "PART_OF", [new LevelSpec("top", true, []), new LevelSpec("mid", false, ["top"])]));
        });
        Sees(cut, "A tree by level");
        await SqlAsync("UPDATE node_type SET owner = 'made-up-module' WHERE name = 'Unit'");

        Press(cut, "Remove");
        Sees(Dialogs, "Remove Unit's hierarchy?");
        ClickFresh(Dialogs, () => Control(Dialogs, "Remove"));

        WaitUntil(() => Snackbar.ShownSnackbars.Any(s => s.Severity == Severity.Warning), "the refusal");
    }

    [Fact]
    public async Task A_yes_no_field_and_grants_taken_from_the_model_file_are_described()
    {
        var cut = await OpenAsync(
            e => e.AddFieldAsync(FieldHome.OfType("Team"), new FieldSpec("remote", FieldType.Boolean)),
            """
            UPDATE model_setting SET security = (security::jsonb
                || '{{"Level": {{"Name": "Sensitivity", "Values": ["public"], "Source": {{"Type": "config"}}}}}}'::jsonb)
            """);
        Sees(cut, "Yes/no");

        await cut.InvokeAsync(() => cut.FindComponent<PageHotkeys>().Instance.OnHotkey("s"));

        Sees(cut, "the model file's users");
    }

    [Fact]
    public async Task What_a_module_looks_after_is_marked_and_has_no_buttons()
    {
        await UseClimbingStoreAsync();
        Services.AddSingleton<ModelEditor>();
        var outline = await Editor.OutlineAsync();
        var derived = outline.Types.First(t => t.Owner is not null);
        var kept = outline.Types.Where(t => t.Owner is null).SelectMany(t => t.Fields).First(f => f.Owner is not null);

        var cut = RenderPage<ModelEditorPage>();

        Sees(cut, $"Derived by {derived.Owner}");
        Assert.Empty(cut.FindAll($"[aria-label='Delete {derived.Name}']"));
        Sees(cut, $"Kept by {kept.Owner}");
    }
}
