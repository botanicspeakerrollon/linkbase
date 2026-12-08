using Bunit;
using Linkbase.Core;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Explore;
using Linkbase.Core.Graph;
using Linkbase.Core.Paths;
using Linkbase.Core.Staging;
using Linkbase.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using FieldType = Linkbase.Data.FieldType;

namespace Linkbase.Tests;

// The corners of the trace tree (a busy record, a very large tree) and of a CSV file that holds links.
[Trait("Category", "Database")]
public sealed class TraceAndLinkImportPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task OpenTraceAsync(GraphNode start)
    {
        var dialogs = Services.GetRequiredService<IDialogService>();
        RenderPage<ExplorePage>();
        await Dialogs.InvokeAsync(() => dialogs.ShowAsync<TraceDialog>("Trace", new DialogParameters<TraceDialog> { { d => d.Start, start } }));
    }

    private void Key(string key) => Dialogs.Find("#trace-tree").KeyDown(new KeyboardEventArgs { Key = key });

    [Fact]
    public async Task A_busy_record_shows_the_first_fifty_links_and_the_rest_on_request()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var prefix = Unique("Busy");
        await ClimbingStore.AddManyAsync(store, "Route", Enumerable.Range(0, 59).Select(i => $"{prefix} {i:000}"), null, "AT", place.CragId);
        await OpenTraceAsync(new GraphNode(place.CragId, "Crag", place.Crag, []));
        await Dialogs.InvokeAsync(() => Dialogs.FindComponent<MudSelect<TraceDirection>>().Instance.ValueChanged.InvokeAsync(TraceDirection.Upstream));

        // Sixty routes are at the crag: fifty are shown, then a row offering the other ten.
        Sees(Dialogs, "Show 10 more");
        Sees(Dialogs, "Show on graph (51)");

        for (var i = 0; i < 51; i++)
        {
            Key("ArrowDown");
        }

        Dialogs.WaitForAssertion(() => Assert.Contains("Show 10 more", Dialogs.Find(".trace-row.active").TextContent));
        Key("ArrowRight");
        Sees(Dialogs, "Show on graph (51)");
        Key("Enter");
        Sees(Dialogs, "Show on graph (61)");
        DoesNotSee(Dialogs, "Show 10 more");

        // Left on a route goes up to the crag, and left there closes the whole tree.
        Key("ArrowLeft");
        Dialogs.WaitForAssertion(() => Assert.Contains(place.Crag, Dialogs.Find(".trace-row.active").TextContent));
        Key("ArrowLeft");
        Sees(Dialogs, "Show on graph (1)");
    }

    [Fact]
    public async Task The_rest_can_be_clicked_for_and_a_record_traced_from_and_back_with_the_buttons()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var prefix = Unique("Many");
        await ClimbingStore.AddManyAsync(store, "Route", Enumerable.Range(0, 52).Select(i => $"{prefix} {i:000}"), null, "AT", place.CragId);
        await OpenTraceAsync(new GraphNode(place.AreaId, "Area", place.Country, []));
        await Dialogs.InvokeAsync(() => Dialogs.FindComponent<MudSelect<TraceDirection>>().Instance.ValueChanged.InvokeAsync(TraceDirection.Upstream));
        Sees(Dialogs, "Show 3 more");

        ClickFresh(Dialogs, () => Dialogs.Find(".trace-more"));
        Sees(Dialogs, "Show on graph (55)");

        // Only links of a kind the crag does not have are followed, so nothing is found.
        var relationships = Dialogs.FindComponents<MudSelect<string>>().First(s => s.Instance.Label == "Relationships");
        await Dialogs.InvokeAsync(() => relationships.Instance.SelectedValuesChanged.InvokeAsync(["CLIMBED_WITH"]));
        Sees(Dialogs, "Nothing is linked that way.");
        await Dialogs.InvokeAsync(() => relationships.Instance.SelectedValuesChanged.InvokeAsync([]));
        Sees(Dialogs, place.Crag);

        ClickFresh(Dialogs, () => Dialogs.Find($"button[aria-label='Trace from {place.Crag}']"));
        Dialogs.WaitForAssertion(() => Assert.Contains(place.Crag, Dialogs.Find(".trace-head").TextContent));
        ClickFresh(Dialogs, () => Dialogs.Find("button[aria-label='Back to the previous record']"));
        Dialogs.WaitForAssertion(() => Assert.Contains(place.Country, Dialogs.Find(".trace-head").TextContent));
        Press(Dialogs, "Close");
    }

    [Fact]
    public async Task A_very_large_tree_stops_at_two_thousand_records_and_says_so()
    {
        var store = await UseClimbingStoreAsync();
        var area = await ClimbingStore.AddCountryAsync(store, Unique("Vast"));
        var prefix = Unique("Wide");
        var crags = await ClimbingStore.AddManyAsync(store, "Crag", Enumerable.Range(0, 41).Select(i => $"{prefix} crag {i:000}"), null, "IN", area);
        foreach (var (crag, index) in crags.Select((c, i) => (c, i)))
        {
            await ClimbingStore.AddManyAsync(store, "Route", Enumerable.Range(0, 50).Select(i => $"{prefix} {index:000} {i:000}"), null, "AT", crag);
        }

        await OpenTraceAsync(new GraphNode(area, "Area", prefix, []));
        await Dialogs.InvokeAsync(() => Dialogs.FindComponent<MudSelect<TraceDirection>>().Instance.ValueChanged.InvokeAsync(TraceDirection.Upstream));

        Dialogs.WaitForAssertion(() => Assert.Contains("Stopped at 2,000 records.", Dialogs.Markup), TimeSpan.FromSeconds(60));
        Sees(Dialogs, "Show on graph (500)");
    }

    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<Linkbase.Core.Security.LabelRepository>();
        Services.AddSingleton<CsvImportService>();
        Services.AddSingleton<ImportStagingService>();
        return factory;
    }

    private static MudSelect<T> Choice<T>(IRenderedComponent<CsvImportPanel> cut, string label, int index = 0) =>
        cut.FindComponents<MudSelect<T>>().Where(s => s.Instance.Label == label).ElementAt(index).Instance;

    private static Task ChooseAsync<T>(IRenderedComponent<CsvImportPanel> cut, EventCallback<T> changed, T value) =>
        cut.InvokeAsync(() => changed.InvokeAsync(value));

    private static void Upload(IRenderedComponent<CsvImportPanel> cut, string text, string file) =>
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(text, file));

    [Fact]
    public async Task A_file_of_links_can_have_its_ends_relationship_and_link_values_chosen()
    {
        await ConsultancyAsync();
        var cut = RenderPage<CsvImportPanel>();
        Upload(cut, "person,project,job,days_a_week\np1,pr1,Made-up role,1\n", "assignments.csv");
        Sees(cut, "assignments.csv: 1 rows, 4 columns.");

        // Choosing a column named after a type chooses the type too, and the relationship the model has between them.
        await ChooseAsync(cut, Choice<int>(cut, "Its key column", 0).ValueChanged, 0);
        await ChooseAsync(cut, Choice<int>(cut, "Its key column", 1).ValueChanged, 1);
        await ChooseAsync(cut, Choice<string>(cut, "From type").ValueChanged, "Person");
        await ChooseAsync(cut, Choice<string>(cut, "To type").ValueChanged, "Project");
        Sees(cut, "The model's WORKS_ON, or type a new one");

        // The relationship box offers the model's own first, then what is typed.
        var box = cut.FindComponent<MudAutocomplete<string>>().Instance;
        Assert.Equal("WORKS_ON", (await box.SearchFunc!("", default)!)!.First());
        Assert.Equal("LED_BY", (await box.SearchFunc!("led by", default)!)!.First());

        await ChooseAsync(cut, Choice<int>(cut, "Role").ValueChanged, 2);
        await cut.InvokeAsync(() => cut.FindComponents<MudCheckBox<bool>>().First().Instance.ValueChanged.InvokeAsync(true));
        Press(cut, "Check");
        Sees(cut, "new link(s)");

        // A relationship the model does not have yet carries no values, so there is nowhere to choose them.
        await cut.InvokeAsync(() => cut.FindComponent<MudAutocomplete<string>>().Instance.ValueChanged.InvokeAsync("mentors on"));
        DoesNotSee(cut, "Needed on every link");
        DoesNotSee(cut, "Update links that are already here");

        // Between two types with nothing between them yet, the box says so.
        await ChooseAsync(cut, Choice<string>(cut, "To type").ValueChanged, "Person");
        Sees(cut, "None between these yet: pick a suggestion or type a name");
    }

    [Fact]
    public async Task A_file_of_records_can_be_remapped_before_it_is_checked()
    {
        await ConsultancyAsync();
        var cut = RenderPage<CsvImportPanel>();
        Upload(cut, "code,title,size\nw1,Made-up widget,3\n", "widgets.csv");
        Sees(cut, "widgets.csv: 1 rows, 3 columns.");

        await ChooseAsync(cut, Choice<string>(cut, "Type").ValueChanged, "Client");
        Press(cut, "Check");
        Sees(cut, "1 new record(s) to add.");

        // Any change means checking again.
        await ChooseAsync(cut, Choice<int>(cut, "Key column").ValueChanged, -1);
        DoesNotSee(cut, "new record(s) to add.");
        Sees(cut, "Matched by name, ignoring case.");
        await ChooseAsync(cut, Choice<int>(cut, "Name column").ValueChanged, 1);
        cut.Find("input[aria-label='Import size']").Change(false);
        await cut.InvokeAsync(() => cut.FindComponents<MudCheckBox<bool>>().First().Instance.ValueChanged.InvokeAsync(true));
        var type = cut.FindComponents<MudSelect<FieldType>>().First().Instance;
        await ChooseAsync(cut, type.ValueChanged, FieldType.Text);
        Press(cut, "Check");
        Sees(cut, "1 new record(s) to add.");

        // The radio buttons switch to links, which need a type at each end.
        var kind = cut.FindComponent<MudRadioGroup<bool>>().Instance;
        await ChooseAsync(cut, kind.ValueChanged, true);
        Press(cut, "Check");
        Told("Choose the types at both ends.");
    }

    [Fact]
    public async Task A_file_that_is_empty_or_too_large_is_refused_in_words()
    {
        await ConsultancyAsync();
        var cut = RenderPage<CsvImportPanel>();

        Upload(cut, new string('x', (int)CsvImportService.MaxBytes + 1), "huge.csv");
        Sees(cut, "exceeds the maximum allowed size");

        Upload(cut, "", "empty.csv");
        Told("empty");
        DoesNotSee(cut, "2. Say what it is");
    }
}
