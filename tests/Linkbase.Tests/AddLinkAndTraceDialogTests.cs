using Bunit;
using Linkbase.Core;
using Linkbase.Core.Explore;
using Linkbase.Core.Paths;
using Linkbase.Core.Records;
using Linkbase.Core.Graph;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// The Add link dialog beyond picking a record that is there, and the trace dialog opening a branch at a time. The names are
// made up.
[Trait("Category", "Database")]
public sealed class AddLinkAndTraceDialogTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private RecordRepository Records => Services.GetRequiredService<RecordRepository>();

    private IDialogService DialogService => Services.GetRequiredService<IDialogService>();

    private async Task<(RecordDetail Person, IDialogReference Dialog)> OpenAddLinkAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<Linkbase.Core.Security.LabelRepository>();

        var key = await Records.CreateAsync("Person", "made-up", new RecordInput("Madeleine Upton", new Dictionary<string, string?>
        {
            ["name_first"] = "Madeleine",
            ["name_last"] = "Upton",
        }));
        await Records.CreateAsync("Team", "first-team", new RecordInput("Invented team", new Dictionary<string, string?> { ["floor"] = "1" }));
        var person = (await Records.GetAsync("Person", key))!;
        var options = await Records.LinkOptionsAsync("Person");

        // Opened on its own, so the dialog has to find the model's history settings for itself.
        RenderPage<Linkbase.Core.Records.RecordListPage>(p => p.Add(x => x.Type, "Team"));
        var dialog = await Dialogs.InvokeAsync(() => DialogService.ShowAsync<LinkDialog>("Add link",
            new DialogParameters<LinkDialog> { { d => d.Record, person }, { d => d.Options, options } }));
        Sees(Dialogs, "Relationship");
        return (person, dialog);
    }

    private async Task ChooseAsync(string otherType)
    {
        var select = Dialogs.FindComponent<MudSelect<LinkOption>>().Instance;
        await Dialogs.InvokeAsync(() => select.OpenMenu());
        Popovers.WaitForAssertion(() => Assert.Contains("Person MEMBER_OF Team", Popovers.Markup));
        await Dialogs.InvokeAsync(() => select.CloseMenu());
        var option = (await Records.LinkOptionsAsync("Person")).Single(o => o.OtherType == otherType);
        await Dialogs.InvokeAsync(() => select.ValueChanged.InvokeAsync(option));
        Sees(Dialogs, $"New {otherType}");
    }

    [Fact]
    public async Task Nothing_is_linked_until_a_relationship_and_a_record_are_chosen_and_cancel_closes()
    {
        var (person, dialog) = await OpenAddLinkAsync();

        Press(Dialogs, "Link");
        Sees(Dialogs, "Choose a relationship");
        Press(Dialogs, "Cancel");

        Assert.True((await dialog.Result)!.Canceled);
        Assert.Empty(await Records.LinksAsync(person.Id));
    }

    [Fact]
    public async Task A_record_made_from_the_dialog_is_chosen_and_linked()
    {
        var (person, dialog) = await OpenAddLinkAsync();
        await ChooseAsync("Team");

        Press(Dialogs, "New Team");
        Sees(Dialogs, "New Team");
        Type(Dialogs, "Name", "Imagined team");
        Type(Dialogs, "Floor", "2");
        Press(Dialogs, "Save");
        Dialogs.WaitForAssertion(() => Assert.Single(Dialogs.FindAll(".mud-dialog")));
        Dialogs.WaitForAssertion(() => Assert.Equal("Imagined team", Field(Dialogs, "Team").QuerySelector("input")!.GetAttribute("value")));
        Press(Dialogs, "Link");

        Assert.False((await dialog.Result)!.Canceled);
        Assert.Equal("Imagined team", (await Records.LinksAsync(person.Id)).Single().Links.Single().OtherName);
    }

    [Fact]
    public async Task A_link_the_model_does_not_allow_is_refused_in_the_dialog()
    {
        var (person, _) = await OpenAddLinkAsync();
        var team = (await Records.GetAsync("Team", "first-team"))!;
        await ChooseAsync("Team");
        Pick(Dialogs, "Team", "invented", "Invented team");

        // Someone else links them first, and nobody is in two teams.
        await Records.AddLinkAsync(person.Id, "MEMBER_OF", team.Id, new Dictionary<string, string?>(), null);
        Press(Dialogs, "Link");

        Dialogs.WaitForAssertion(() => Assert.NotEmpty(Dialogs.FindAll(".mud-dialog .mud-alert")));
        Assert.Single((await Records.LinksAsync(person.Id)).Single().Links);
    }

    private async Task<(string Country, string Crag)> OpenTraceAsync()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        RenderPage<ExplorePage>();
        var schema = await Services.GetRequiredService<IGraphRepository>().SchemaAsync();
        var start = new GraphNode(place.AreaId, "Area", place.Country, []);
        await Dialogs.InvokeAsync(() => DialogService.ShowAsync<TraceDialog>("Trace", new DialogParameters<TraceDialog> { { d => d.Start, start }, { d => d.Schema, schema } }));
        await Dialogs.InvokeAsync(() => Dialogs.FindComponent<MudSelect<TraceDirection>>().Instance.ValueChanged.InvokeAsync(TraceDirection.Upstream));
        return (place.Country, place.Crag);
    }

    private IReadOnlyList<AngleSharp.Dom.IElement> TraceRows() => Dialogs.FindAll(".trace-row");

    [Fact]
    public async Task With_one_level_open_a_branch_is_read_when_it_is_clicked_and_a_leaf_does_nothing()
    {
        var (_, crag) = await OpenTraceAsync();
        await Dialogs.InvokeAsync(() => Dialogs.FindComponent<MudNumericField<int>>().Instance.ValueChanged.InvokeAsync(1));
        Dialogs.WaitForAssertion(() => Assert.Equal(2, TraceRows().Count));

        ClickFresh(Dialogs, () => TraceRows()[1]);
        Dialogs.WaitForAssertion(() => Assert.True(TraceRows().Count > 2));
        var opened = TraceRows().Count;

        // The last row has nothing further on, so clicking it only selects it.
        ClickFresh(Dialogs, () => TraceRows()[^1]);
        Dialogs.WaitForAssertion(() => Assert.Contains("active", TraceRows()[^1].ClassName));
        Assert.Equal(opened, TraceRows().Count);

        ClickFresh(Dialogs, () => TraceRows()[1]);
        Dialogs.WaitForAssertion(() => Assert.Equal(2, TraceRows().Count));
        Assert.Contains(crag, TraceRows()[1].TextContent);
    }

    [Fact]
    public async Task The_lists_of_directions_and_relationships_offer_every_choice()
    {
        await OpenTraceAsync();

        var direction = Dialogs.FindComponent<MudSelect<TraceDirection>>().Instance;
        await Dialogs.InvokeAsync(() => direction.OpenMenu());
        Popovers.WaitForAssertion(() => Assert.Contains("Both ways", Popovers.Markup));
        await Dialogs.InvokeAsync(() => direction.CloseMenu());

        var relationships = Dialogs.FindComponents<MudSelect<string>>().First(s => s.Instance.Label == "Relationships").Instance;
        await Dialogs.InvokeAsync(() => relationships.OpenMenu());
        var relTypes = (await Services.GetRequiredService<IGraphRepository>().SchemaAsync()).RelTypes;
        Assert.NotEmpty(relTypes);
        Popovers.WaitForAssertion(() => Assert.All(relTypes, relType => Assert.Contains($">{relType}<", Popovers.Markup)));
    }
}
