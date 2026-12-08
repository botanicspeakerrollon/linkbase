using Bunit;
using Linkbase.Components.Layout;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using FieldType = Linkbase.Data.FieldType;

namespace Linkbase.Tests;

// The model page where it edits what links carry, describes where grants come from, and is refused.
[Trait("Category", "Database")]
public sealed class ModelPagesCornerTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private ModelFactory _factory = null!;

    private async Task<IRenderedComponent<ModelEditorPage>> OpenAsync(Func<ModelEditor, Task>? setup = null, string? sql = null)
    {
        _factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(_factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        if (sql is not null)
        {
            await using var db = _factory.CreateDbContext();
            await db.Database.ExecuteSqlRawAsync(sql);
        }

        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(_factory);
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

    private static Task KeyAsync(IRenderedComponent<ModelEditorPage> cut, string key) =>
        cut.InvokeAsync(() => cut.FindComponent<PageHotkeys>().Instance.OnHotkey(key));

    private void ReasonGiven() => Type(Dialogs, "Note", "Made-up reason");

    [Fact]
    public async Task What_links_carry_can_be_added_edited_renamed_retyped_and_deleted()
    {
        var cut = await OpenAsync();
        await KeyAsync(cut, "r");
        Sees(cut, "Person WORKS_ON Project");

        ClickFresh(cut, () => cut.FindAll(".mud-paper").First(p => p.TextContent.Contains("Person WORKS_ON Project", StringComparison.Ordinal) && p.QuerySelector("[aria-label^='Edit Person WORKS_ON']") is not null)
            .QuerySelectorAll("button").First(b => b.TextContent.Trim() == "Value"));
        Sees(Dialogs, "to Person WORKS_ON Project");
        Type(Dialogs, "Key", "note");
        Press(Dialogs, "Add");
        Sees(cut, "note");

        ClickFresh(cut, () => cut.Find("[aria-label='Edit note']"));
        Sees(Dialogs, "Edit note");
        Press(Dialogs, "Save");
        Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".mud-dialog")));

        ClickFresh(cut, () => cut.Find("[aria-label='Rename note']"));
        Type(Dialogs, "New key", "remark");
        Press(Dialogs, "Rename");
        Sees(cut, "remark");

        ClickFresh(cut, () => cut.Find("[aria-label=\"Change remark's type\"]"));
        Sees(Dialogs, "New type");
        Press(Dialogs, "Cancel");
        Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".mud-dialog")));

        // No link has a value for it, so it goes at the first question.
        ClickFresh(cut, () => cut.Find("[aria-label='Delete remark']"));
        Press(Dialogs, "Delete");
        Told("Deleted remark.");
        DoesNotSee(cut, "remark");
    }

    [Fact]
    public async Task A_second_thought_keeps_a_field_that_has_values()
    {
        var cut = await OpenAsync();

        ClickFresh(cut, () => cut.Find("[aria-label='Delete sector']"));
        Press(Dialogs, "Delete");
        Sees(Dialogs, "have a value for sector");
        Press(Dialogs, "Cancel");

        Sees(cut, "sector");
    }

    [Fact]
    public async Task The_number_keys_move_between_the_tabs_and_each_grant_source_is_described()
    {
        var cut = await OpenAsync(sql: """
            UPDATE model_setting SET security = (security::jsonb
                || '{{"Level": {{"Name": "Sensitivity", "Values": ["public"], "Source": {{"Type": "claims", "Claim": "groups"}}}}}}'::jsonb
                || '{{"AnyOf": {{"Name": "Practice", "Source": {{"Type": "custom", "Provider": "made-up-directory"}}}}}}'::jsonb
                || '{{"AllOf": {{"Name": "NDA", "Source": {{"Type": "api", "Url": "https://directory.example/{{user}}", "Path": "ndas", "CacheSeconds": 90}}}}}}'::jsonb)
            """);

        await KeyAsync(cut, "s");

        Sees(cut, "the sign-in's groups claim");
        Sees(cut, "the made-up-directory provider");
        Sees(cut, "an API, cached for 90 s");
        await KeyAsync(cut, "t");
        Sees(cut, "name_first");
    }

    [Fact]
    public async Task Adding_a_field_that_is_already_there_is_refused_and_keeps_the_dialog_open()
    {
        var cut = await OpenAsync();

        Press(cut, "Field");
        Type(Dialogs, "Key", "name_first");
        Press(Dialogs, "Add");

        WaitUntil(() => Snackbar.ShownSnackbars.Any(), "the refusal");
        Sees(Dialogs, "Add a field to Person");
    }

    [Fact]
    public async Task A_choice_field_is_added_with_its_options_and_every_type_is_named()
    {
        var cut = await OpenAsync();
        Press(cut, "Field");
        var type = Dialogs.FindComponent<MudSelect<FieldType>>().Instance;

        Assert.Equal(["Text", "Number", "Date", "Yes/no", "Choice", "Image"],
            new[] { FieldType.Text, FieldType.Number, FieldType.Date, FieldType.Boolean, FieldType.Choice, FieldType.Image }.Select(t => type.ToStringFunc!(t)!));

        Type(Dialogs, "Key", "shift");
        await Dialogs.InvokeAsync(() => type.ValueChanged.InvokeAsync(FieldType.Choice));
        Sees(Dialogs, "One per line, up to 50.");
        Type(Dialogs, "Options", "early\nlate");
        Press(Dialogs, "Add");

        Sees(cut, "Choice (2)");
    }
}
