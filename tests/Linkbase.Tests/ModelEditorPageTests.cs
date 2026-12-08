using Bunit;
using Linkbase.Core;
using Linkbase.Core.History;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// The /model page: ModelEditorPage, tried against the example consultancy model.
[Trait("Category", "Database")]
public sealed class ModelEditorPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<IRenderedComponent<ModelEditorPage>> OpenAsync(Func<ModelEditor, Task>? setup = null)
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<Linkbase.Core.Records.RecordRepository>();
        Services.AddSingleton<ModelEditor>();
        if (setup is not null)
        {
            await setup(Services.GetRequiredService<ModelEditor>());
        }

        var cut = RenderPage<ModelEditorPage>();
        Sees(cut, "Person");
        return cut;
    }

    private static void OpenTab<T>(IRenderedComponent<T> cut, string name)
        where T : IComponent
    {
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".mud-tab"), t => t.TextContent.Trim() == name));
        ClickFresh(cut, () => cut.FindAll(".mud-tab").First(t => t.TextContent.Trim() == name));
    }

    [Fact]
    public async Task Shows_every_type_with_its_fields_and_record_count()
    {
        var cut = await OpenAsync();

        Sees(cut, "Person");
        Sees(cut, "Team");
        Sees(cut, "Client");
        Sees(cut, "Project");
        Sees(cut, "name_first");
        Sees(cut, "skills");
        Sees(cut, "8 record(s)");
    }

    [Fact]
    public async Task Someone_who_is_not_an_administrator_sees_the_model_without_the_buttons()
    {
        NotAnAdministrator();
        var cut = await OpenAsync();

        Sees(cut, "Only an administrator can change it");
        Sees(cut, "skills");
        DoesNotSee(cut, "Add type");
        Assert.Empty(cut.FindAll("button[aria-label^='Delete']"));
        Assert.Empty(cut.FindAll("button[aria-label^='Rename']"));

        OpenTab(cut, "Relationships (r)");
        Sees(cut, "Person WORKS_ON Project");
        DoesNotSee(cut, "Add relationship");
        Assert.Empty(cut.FindAll("button[aria-label^='Delete']"));
        Assert.Empty(cut.FindAll("button[aria-label^='Rename']"));

        // The buttons are only hidden; the editor refuses on its own.
        var refused = await Assert.ThrowsAsync<LinkbaseValidationException>(() =>
            Services.GetRequiredService<ModelEditor>().RenameRelationshipAsync("Person", "WORKS_ON", "Project", "STAFFS"));
        Assert.Equal(Linkbase.Core.Security.AdminAccess.RefusedMessage, refused.Message);
    }

    [Fact]
    public async Task An_administrator_sees_the_buttons()
    {
        var cut = await OpenAsync();

        Sees(cut, "Add type");
        DoesNotSee(cut, "Only an administrator can change it");
        Assert.NotEmpty(cut.FindAll("button[aria-label='Delete skills']"));
    }

    [Fact]
    public async Task Security_tab_shows_the_models_parts_and_where_grants_come_from()
    {
        var cut = await OpenAsync();

        OpenTab(cut, "Security (s)");

        Sees(cut, "set in the model file");
        Sees(cut, "Ordered level");
        Sees(cut, "the model file's users");
    }

    [Fact]
    public async Task Relationships_tab_shows_every_relationship_with_its_values()
    {
        var cut = await OpenAsync();

        OpenTab(cut, "Relationships (r)");

        Sees(cut, "Person WORKS_ON Project");
        Sees(cut, "role");
        Sees(cut, "days_a_week");
        Sees(cut, "Required");
    }

    [Fact]
    public async Task Adds_a_type_through_the_dialog()
    {
        var cut = await OpenAsync();

        Press(cut, "Add type");
        Sees(Dialogs, "Add a type");
        Type(Dialogs, "Name", "Supplier");
        Press(Dialogs, "Add");

        Sees(cut, "Supplier");
    }

    [Fact]
    public async Task Refuses_a_bad_type_name_and_keeps_the_dialog_open()
    {
        var cut = await OpenAsync();

        Press(cut, "Add type");
        Type(Dialogs, "Name", "supplier");
        Press(Dialogs, "Add");

        Told("A type's name is letters and digits");
        Sees(Dialogs, "Add a type");
    }

    [Fact]
    public async Task Adds_a_text_field_to_a_type()
    {
        var cut = await OpenAsync();

        Press(cut, "Field");
        Sees(Dialogs, "Add a field to Person");
        Type(Dialogs, "Key", "nickname");
        Press(Dialogs, "Add");

        Sees(cut, "nickname");
    }

    [Fact]
    public async Task Deleting_a_field_with_values_asks_again_before_discarding()
    {
        var cut = await OpenAsync();

        ClickFresh(cut, () => cut.Find("[aria-label='Delete sector']"));
        Sees(Dialogs, "Delete sector?");
        Press(Dialogs, "Delete");

        Sees(Dialogs, "have a value for sector");
        Press(Dialogs, "Delete anyway");

        DoesNotSee(cut, "sector");
    }

    [Fact]
    public async Task Hierarchy_says_what_a_type_needs_before_it_can_be_a_tree()
    {
        var cut = await OpenAsync();

        ClickFresh(cut, () => cut.FindAll("button").First(b => b.TextContent.Trim() == "Hierarchy"));

        Sees(Dialogs, "needs a required choice field");
        Press(Dialogs, "Cancel");
    }

    [Fact]
    public async Task Changing_a_fields_type_stops_when_a_value_does_not_fit_and_keeps_the_dialog_open()
    {
        var cut = await OpenAsync();

        ClickFresh(cut, () => cut.Find("[aria-label^='Change sector']"));
        Sees(Dialogs, "sector is text now.");
        Press(Dialogs, "Change type");

        WaitUntil(() => Snackbar.ShownSnackbars.Any(), "a message about the values that don't fit");
        Sees(Dialogs, "New type");
    }

    [Fact]
    public async Task A_relationships_rules_can_be_edited_and_the_dialog_can_be_cancelled()
    {
        var cut = await OpenAsync();
        OpenTab(cut, "Relationships (r)");

        ClickFresh(cut, () => cut.Find("[aria-label^='Edit Person WORKS_ON']"));
        Sees(Dialogs, "Max links (optional)");
        Type(Dialogs, "Max links (optional)", "5");
        Press(Dialogs, "Save");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Max links (optional)", Dialogs.Markup));

        ClickFresh(cut, () => cut.Find("[aria-label^='Edit Person WORKS_ON']"));
        Sees(Dialogs, "Max links (optional)");
        Press(Dialogs, "Cancel");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Max links (optional)", Dialogs.Markup));
    }

    [Fact]
    public async Task A_relationship_can_be_added_between_two_types()
    {
        var cut = await OpenAsync();
        OpenTab(cut, "Relationships (r)");

        Press(cut, "Add relationship");
        Sees(Dialogs, "From type");
        Type(Dialogs, "Relationship", "MENTORS");
        Press(Dialogs, "Add");

        // Both types start as the first one, so it links that type to itself.
        Sees(cut, "MENTORS");
    }

    [Fact]
    public async Task A_hierarchy_is_set_from_a_choice_field_and_a_relationship_to_itself_and_can_be_edited_again()
    {
        var cut = await OpenAsync();
        var editor = Services.GetRequiredService<ModelEditor>();
        await editor.AddTypeAsync("Unit");
        await editor.AddFieldAsync(FieldHome.OfType("Unit"), new FieldSpec("level", FieldType.Choice, ["top", "mid"], Required: true));
        await editor.AddRelationshipAsync("Unit", "PART_OF", "Unit");
        var dialogs = Services.GetRequiredService<MudBlazor.IDialogService>();

        async Task<MudBlazor.IDialogReference> OpenDialogAsync()
        {
            var outline = await editor.OutlineAsync();
            return await Dialogs.InvokeAsync(() => dialogs.ShowAsync<HierarchyDialog>("Unit's hierarchy", new MudBlazor.DialogParameters<HierarchyDialog>
            {
                { d => d.Type, outline.Types.Single(t => t.Name == "Unit") }, { d => d.Relationships, outline.Relationships },
                { d => d.Settings, new HistorySettings(false, false) },
            }));
        }

        await OpenDialogAsync();
        Sees(Dialogs, "Level field");
        Sees(Dialogs, "Unit PART_OF Unit");
        // The top level has no parent. The other one may sit under it.
        await SetAsync(Dialogs, Dialogs.FindComponents<MudBlazor.MudCheckBox<bool>>()[0].Instance.ValueChanged, true);
        Dialogs.WaitForAssertion(() => Assert.Contains("May be under", Dialogs.Markup));
        var under = Dialogs.FindComponents<MudBlazor.MudSelect<string>>().First(c => c.Instance.Label == "May be under");
        await SetAsync<MudBlazor.MudDialogProvider, IReadOnlyCollection<string?>?>(Dialogs, under.Instance.SelectedValuesChanged, (IReadOnlyCollection<string?>)["top"]);
        Press(Dialogs, "Save");

        Dialogs.WaitForAssertion(() => Assert.DoesNotContain("Level field", Dialogs.Markup));
        var saved = (await editor.OutlineAsync()).Types.Single(t => t.Name == "Unit").Hierarchy;
        Assert.NotNull(saved);
        Assert.Equal("PART_OF", saved.Via);
        Assert.Equal(["top"], saved.Levels.Single(l => l.Kind == "mid").Under);

        // Opened again it starts from what was saved, and Cancel changes nothing.
        await OpenDialogAsync();
        Sees(Dialogs, "At the top, with no parent");
        Press(Dialogs, "Cancel");
        Dialogs.WaitForAssertion(() => Assert.DoesNotContain("Level field", Dialogs.Markup));
    }

    [Fact]
    public async Task A_hierarchy_needs_a_relationship_to_itself_that_is_not_required()
    {
        await OpenAsync();
        var editor = Services.GetRequiredService<ModelEditor>();
        await editor.AddTypeAsync("Unit");
        await editor.AddFieldAsync(FieldHome.OfType("Unit"), new FieldSpec("level", FieldType.Choice, ["top", "mid"], Required: true));
        var outline = await editor.OutlineAsync();

        await Dialogs.InvokeAsync(() => Services.GetRequiredService<MudBlazor.IDialogService>().ShowAsync<HierarchyDialog>("Unit's hierarchy", new MudBlazor.DialogParameters<HierarchyDialog>
        {
            { d => d.Type, outline.Types.Single(t => t.Name == "Unit") }, { d => d.Relationships, outline.Relationships },
        }));

        Sees(Dialogs, "needs a relationship to itself");
    }

    [Fact]
    public async Task A_type_can_be_edited_and_an_unused_one_deleted_but_a_used_one_is_refused()
    {
        var cut = await OpenAsync(e => e.AddTypeAsync("Supplier"));
        Sees(cut, "Supplier");

        ClickFresh(cut, () => cut.Find("[aria-label='Edit Supplier']"));
        Sees(Dialogs, "Edit Supplier");
        Type(Dialogs, "Colour (optional)", "#3a7bd5");
        Press(Dialogs, "Save");
        Dialogs.WaitForAssertion(() => Assert.DoesNotContain("Edit Supplier", Dialogs.Markup));
        ClickFresh(cut, () => cut.Find("[aria-label='Edit Supplier']"));
        Press(Dialogs, "Cancel");

        ClickFresh(cut, () => cut.Find("[aria-label='Delete Person']"));
        Press(Dialogs, "Delete");
        WaitUntil(() => Snackbar.ShownSnackbars.Any(), "a refusal, because Person has records");
        Sees(cut, "Person");

        ClickFresh(cut, () => cut.Find("[aria-label='Delete Supplier']"));
        Press(Dialogs, "Delete");
        DoesNotSee(cut, "Supplier");
    }

    [Fact]
    public async Task A_field_can_be_edited_renamed_and_retyped_from_the_page()
    {
        var cut = await OpenAsync(e => e.AddFieldAsync(FieldHome.OfType("Person"), new FieldSpec("nickname", FieldType.Text)));
        Sees(cut, "nickname");

        ClickFresh(cut, () => cut.Find("[aria-label^='Edit nickname']"));
        Press(Dialogs, "Cancel");
        Dialogs.WaitForAssertion(() => Assert.DoesNotContain("Cancel", Dialogs.Markup));

        ClickFresh(cut, () => cut.Find("[aria-label^='Rename nickname']"));
        Type(Dialogs, "New key", "alias");
        Press(Dialogs, "Rename");
        Sees(cut, "alias");

        ClickFresh(cut, () => cut.Find("[aria-label^='Change alias']"));
        Sees(Dialogs, "New type");
        Press(Dialogs, "Cancel");
        Dialogs.WaitForAssertion(() => Assert.DoesNotContain("New type", Dialogs.Markup));
    }

    [Fact]
    public async Task A_relationship_can_be_renamed_and_deleted_from_the_page_unless_it_has_links()
    {
        var cut = await OpenAsync(e => e.AddRelationshipAsync("Person", "MENTORS", "Person"));
        OpenTab(cut, "Relationships (r)");
        Sees(cut, "Person MENTORS Person");

        ClickFresh(cut, () => cut.Find("[aria-label^='Rename Person MENTORS']"));
        Type(Dialogs, "New name", "COACHES");
        Press(Dialogs, "Rename");
        Sees(cut, "Person COACHES Person");

        ClickFresh(cut, () => cut.Find("[aria-label^='Delete Person WORKS_ON']"));
        Press(Dialogs, "Delete");
        WaitUntil(() => Snackbar.ShownSnackbars.Any(), "a refusal, because the relationship has links");
        Sees(cut, "Person WORKS_ON Project");

        ClickFresh(cut, () => cut.Find("[aria-label^='Delete Person COACHES']"));
        Press(Dialogs, "Delete");
        DoesNotSee(cut, "COACHES");
    }

    [Fact]
    public async Task A_hierarchy_can_be_removed_from_the_page_and_the_tab_hotkeys_switch_tabs()
    {
        var cut = await OpenAsync(async e =>
        {
            await e.AddTypeAsync("Unit");
            await e.AddFieldAsync(FieldHome.OfType("Unit"), new FieldSpec("level", FieldType.Choice, ["top", "mid"], Required: true));
            await e.AddRelationshipAsync("Unit", "PART_OF", "Unit");
            await e.SetHierarchyAsync("Unit", new HierarchySpec("level", "PART_OF", [new LevelSpec("top", true, []), new LevelSpec("mid", false, ["top"])]), null);
        });
        var editor = Services.GetRequiredService<ModelEditor>();

        ClickFresh(cut, () => cut.FindAll("button").First(b => b.TextContent.Trim() == "Remove"));
        Sees(Dialogs, "Records keep their level");
        Press(Dialogs, "Remove");
        // The page reloads once the change is saved. Wait for that, then read the database outside the renderer: blocking
        // on a query inside WaitForAssertion deadlocks, because the query's continuation needs the thread that's blocked.
        DoesNotSee(cut, "A tree by");
        Assert.Null((await editor.OutlineAsync()).Types.Single(t => t.Name == "Unit").Hierarchy);

        await cut.InvokeAsync(() => cut.Instance.GetType().GetMethod("OnHotkeyAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(cut.Instance, ["r"]) as Task ?? Task.CompletedTask);
        Sees(cut, "Person WORKS_ON Project");
    }
}
