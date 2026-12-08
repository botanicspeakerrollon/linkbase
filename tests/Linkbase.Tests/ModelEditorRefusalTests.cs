using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Data;

namespace Linkbase.Tests;

// What the model editor turns away and why, and the conversions it makes between field types. A refused edit changes nothing,
// so many are tried against one database. Beyond the cases in ModelEditorTests.
[Trait("Category", "Database")]
public sealed class ModelEditorRefusalTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<(ModelEditor Editor, RecordRepository Records)> ExampleAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        return (new ModelEditor(factory), new RecordRepository(factory, RecordHooks.None, Linkbase.Core.Security.FieldPolicy.Unrestricted));
    }

    private static async Task RefusedAsync(string says, Func<Task> edit)
    {
        var refused = await Assert.ThrowsAsync<LinkbaseValidationException>(edit);
        Assert.Contains(says, refused.Message);
    }

    private static readonly FieldHome Person = FieldHome.OfType("Person");
    private static readonly FieldHome Team = FieldHome.OfType("Team");
    private static readonly FieldHome Project = FieldHome.OfType("Project");
    private static readonly FieldHome WorksOn = FieldHome.OfLink("Person", "WORKS_ON", "Project");

    [Fact]
    public async Task A_field_that_could_not_work_is_refused()
    {
        var (editor, _) = await ExampleAsync();
        Task Add(FieldSpec spec, FieldHome? home = null) => editor.AddFieldAsync(home ?? Team, spec);

        await RefusedAsync("lower case letters", () => Add(new FieldSpec("Bad Key", FieldType.Text)));
        await RefusedAsync("and not name", () => Add(new FieldSpec("name", FieldType.Text)));
        await RefusedAsync("already has a field called floor", () => Add(new FieldSpec("floor", FieldType.Number)));
        await RefusedAsync("between 1 and", () => Add(new FieldSpec("size", FieldType.Choice)));
        await RefusedAsync("has an empty option", () => Add(new FieldSpec("size", FieldType.Choice, ["small", " "])));
        await RefusedAsync("more than once", () => Add(new FieldSpec("size", FieldType.Choice, ["small", "Small"])));
        await RefusedAsync("up to 100 characters", () => Add(new FieldSpec("size", FieldType.Choice, [new string('a', 101)])));
        await RefusedAsync("A description is up to", () => Add(new FieldSpec("size", FieldType.Text, Description: new string('a', 5000))));
        await RefusedAsync("A group is up to", () => Add(new FieldSpec("size", FieldType.Text, Group: new string('a', 500))));
        await RefusedAsync("can't have a group", () => Add(new FieldSpec("size", FieldType.Text, Group: "Size"), WorksOn));
        await RefusedAsync("can't have several values", () => Add(new FieldSpec("size", FieldType.Boolean, Multiple: true)));
        await RefusedAsync("have no size, so it can't be required", () => Add(new FieldSpec("size", FieldType.Text, Required: true)));
        await RefusedAsync("There is no relationship", () => Add(new FieldSpec("size", FieldType.Text), FieldHome.OfLink("Team", "OWNS", "Client")));
        await RefusedAsync("There is no type called Nobody", () => Add(new FieldSpec("size", FieldType.Text), FieldHome.OfType("Nobody")));
    }

    [Fact]
    public async Task A_change_to_a_field_that_would_lose_or_break_something_is_refused()
    {
        var (editor, _) = await ExampleAsync();

        await RefusedAsync("Use Change type", () => editor.UpdateFieldAsync(Team, new FieldSpec("floor", FieldType.Text)));
        await RefusedAsync("has no field called height", () => editor.UpdateFieldAsync(Team, new FieldSpec("height", FieldType.Text)));
        await RefusedAsync("holds several values", () => editor.ChangeFieldTypeAsync(Person, "skills", FieldType.Number));
        await RefusedAsync("is already a number", () => editor.ChangeFieldTypeAsync(Team, "floor", FieldType.Number));
        await RefusedAsync("is already an image", () => editor.ChangeFieldTypeAsync(FieldHome.OfType("Client"), "image", FieldType.Image));
        await RefusedAsync("can't go straight from a number to a date", () => editor.ChangeFieldTypeAsync(Team, "floor", FieldType.Date));
        await RefusedAsync("can't go straight from a date to a yes/no", () => editor.ChangeFieldTypeAsync(Project, "started", FieldType.Boolean));
        await RefusedAsync("already has that name", () => editor.RenameFieldAsync(Team, "floor", "floor"));
        await RefusedAsync("already has a field called status", () => editor.RenameFieldAsync(Project, "budget", "status"));
        await RefusedAsync("name template uses {name_first}", () => editor.DeleteFieldAsync(Person, "name_first"));
    }

    [Fact]
    public async Task A_fields_description_and_group_can_be_changed_and_it_can_be_made_required_once_filled()
    {
        var (editor, _) = await ExampleAsync();

        await editor.UpdateFieldAsync(Team, new FieldSpec("floor", FieldType.Number, Required: true, Description: " Where they sit ", Group: "Office"));

        var field = (await editor.OutlineAsync()).Types.Single(t => t.Name == "Team").Fields.Single(f => f.Key == "floor");
        Assert.Equal((true, "Where they sit", "Office"), (field.Required, field.Description, field.Group));
    }

    [Theory]
    [InlineData(FieldType.Number, "12.5", "twelve")]
    [InlineData(FieldType.Date, "2026-03-04", "4 March")]
    [InlineData(FieldType.Boolean, " TRUE ", "perhaps")]
    public async Task Text_becomes_another_type_only_when_every_value_fits(FieldType to, string fits, string misfit)
    {
        var (editor, records) = await ExampleAsync();
        await editor.AddFieldAsync(Team, new FieldSpec("note", FieldType.Text));
        var good = await records.CreateAsync("Team", null, new RecordInput("Made-up team A", new Dictionary<string, string?> { ["note"] = fits, ["floor"] = "1" }));
        var bad = await records.CreateAsync("Team", null, new RecordInput("Made-up team B", new Dictionary<string, string?> { ["note"] = misfit, ["floor"] = "2" }));

        await RefusedAsync($"such as \"{misfit}\"", () => editor.ChangeFieldTypeAsync(Team, "note", to));

        await records.DeleteAsync($"team:{bad}");
        await editor.ChangeFieldTypeAsync(Team, "note", to);
        Assert.Equal(to, (await editor.OutlineAsync()).Types.Single(t => t.Name == "Team").Fields.Single(f => f.Key == "note").Type);

        // And back again, which every value can do.
        await editor.ChangeFieldTypeAsync(Team, "note", FieldType.Text);
        Assert.NotNull(good);
    }

    [Fact]
    public async Task A_date_that_looks_right_but_is_not_a_day_is_refused_with_the_databases_reason()
    {
        var (editor, records) = await ExampleAsync();
        await editor.AddFieldAsync(Team, new FieldSpec("opened", FieldType.Text));
        await records.CreateAsync("Team", null, new RecordInput("Made-up team", new Dictionary<string, string?> { ["opened"] = "2026-02-30", ["floor"] = "1" }));

        await RefusedAsync("A value of opened isn't a date", () => editor.ChangeFieldTypeAsync(Team, "opened", FieldType.Date));
    }

    private static HierarchySpec Tree(params LevelSpec[] levels) => new("level", "PARENT_OF", levels);

    private static readonly LevelSpec Top = new("top", true, []);
    private static readonly LevelSpec Sub = new("sub", false, ["top"]);

    private async Task<ModelEditor> AreasAsync()
    {
        var (editor, _) = await ExampleAsync();
        await editor.AddTypeAsync("Area");
        await editor.AddRelationshipAsync("Area", "PARENT_OF", "Area");
        await editor.AddFieldAsync(FieldHome.OfType("Area"), new FieldSpec("level", FieldType.Choice, ["top", "sub"], Required: true));
        return editor;
    }

    [Fact]
    public async Task A_hierarchy_that_could_not_hold_a_tree_is_refused()
    {
        var editor = await AreasAsync();
        Task Set(HierarchySpec spec) => editor.SetHierarchyAsync("Area", spec);

        await RefusedAsync("no such field called kind", () => Set(Tree(Top, Sub) with { By = "kind" }));
        await RefusedAsync("has no relationship Area INSIDE Area", () => Set(Tree(Top, Sub) with { Via = "INSIDE" }));
        await RefusedAsync("A hierarchy needs levels", () => Set(Tree()));
        await RefusedAsync("is there more than once", () => Set(Tree(Top, Top)));
        await RefusedAsync("isn't one of Level's options", () => Set(Tree(Top, Sub, new LevelSpec("other", false, ["top"]))));
        await RefusedAsync("option sub has no level", () => Set(Tree(Top)));
        await RefusedAsync("has to be at the top", () => Set(Tree(new LevelSpec("top", false, ["sub"]), Sub)));
        await RefusedAsync("can't be under anything", () => Set(Tree(new LevelSpec("top", true, ["sub"]), Sub)));
        await RefusedAsync("needs the levels it may be in", () => Set(Tree(Top, new LevelSpec("sub", false, []))));
        await RefusedAsync("which isn't a level", () => Set(Tree(Top, new LevelSpec("sub", false, ["middle"]))));
        await RefusedAsync("can't be reached from a top level", () => Set(Tree(Top, new LevelSpec("sub", false, ["sub"]))));

        await editor.AddFieldAsync(FieldHome.OfType("Area"), new FieldSpec("loose", FieldType.Choice, ["top", "sub"]));
        await RefusedAsync("needs to be required", () => Set(Tree(Top, Sub) with { By = "loose" }));
    }

    [Fact]
    public async Task What_a_hierarchy_rests_on_cannot_be_taken_away_while_it_stands()
    {
        var editor = await AreasAsync();
        var area = FieldHome.OfType("Area");
        await editor.SetHierarchyAsync("Area", Tree(Top, Sub));

        await RefusedAsync("stays required and keeps its options", () => editor.UpdateFieldAsync(area, new FieldSpec("level", FieldType.Choice, ["top", "sub"])));
        await RefusedAsync("stays required and keeps its options", () => editor.UpdateFieldAsync(area, new FieldSpec("level", FieldType.Choice, ["top"], Required: true)));
        await RefusedAsync("has to stay a choice", () => editor.ChangeFieldTypeAsync(area, "level", FieldType.Text));
        await RefusedAsync("Take the hierarchy away first", () => editor.DeleteFieldAsync(area, "level"));
        await RefusedAsync("hierarchy goes via PARENT_OF", () => editor.DeleteRelationshipAsync("Area", "PARENT_OF", "Area"));

        // Renaming the field is allowed, and the hierarchy follows it.
        await editor.RenameFieldAsync(area, "level", "tier");
        Assert.Equal("tier", (await editor.OutlineAsync()).Types.Single(t => t.Name == "Area").Hierarchy!.By);
    }

    [Fact]
    public async Task A_name_template_has_to_name_fields_people_fill_in_one_at_a_time()
    {
        var (editor, _) = await ExampleAsync();
        Task Template(string template) => editor.UpdateTypeAsync("Person", null, null, template);

        await RefusedAsync("text with fields in braces", () => Template("Everyone"));
        await RefusedAsync("text with fields in braces", () => Template("{name_first"));
        await RefusedAsync("isn't a field of Person", () => Template("{nickname}"));
        await RefusedAsync("a field with one value", () => Template("{skills}"));
        await RefusedAsync("A colour is written like", () => editor.UpdateTypeAsync("Team", "red", null, null));
        await RefusedAsync("hidden from some people", () => editor.UpdateTypeAsync("Project", null, null, "{budget}"));
    }

    [Fact]
    public async Task A_relationship_change_that_the_links_already_there_do_not_fit_is_refused()
    {
        var (editor, _) = await ExampleAsync();

        await RefusedAsync("can't start out required", () => editor.AddRelationshipAsync("Person", "MENTORS", "Person", required: true));
        await RefusedAsync("already a relationship", () => editor.AddRelationshipAsync("Person", "MEMBER_OF", "Team"));
        await RefusedAsync("already has that name", () => editor.RenameRelationshipAsync("Person", "MEMBER_OF", "Team", "MEMBER_OF"));
        await editor.AddRelationshipAsync("Person", "LEADS", "Team");
        await RefusedAsync("already a relationship", () => editor.RenameRelationshipAsync("Person", "LEADS", "Team", "MEMBER_OF"));
        await RefusedAsync("have no LEADS Team link", () => editor.SetRelationshipRulesAsync("Person", "LEADS", "Team", required: true, max: null));
        await RefusedAsync("already have more than 1", () => editor.SetRelationshipRulesAsync("Person", "WORKS_ON", "Project", required: false, max: 1));
    }
}
