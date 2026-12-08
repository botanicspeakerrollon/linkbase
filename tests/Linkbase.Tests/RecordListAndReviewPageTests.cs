using Bunit;
using Linkbase.Core;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Records;
using Linkbase.Core.Staging;
using Linkbase.Core.Views;
using Linkbase.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;

namespace Linkbase.Tests;

// Sorting, filtering and linking to a list of records, and working through a staged import, on the example consultancy.
[Trait("Category", "Database")]
public sealed class RecordListAndReviewPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<Linkbase.Core.History.HistoryRepository>();
        Services.AddSingleton<Linkbase.Core.Security.LabelRepository>();
        Services.AddSingleton<SavedViewRepository>();
        Services.AddSingleton<CsvImportService>();
        Services.AddSingleton<ImportStagingService>();
        return factory;
    }

    private IRenderedComponent<RecordListPage> List(string type, string? view = null)
    {
        if (view is not null)
        {
            Services.GetRequiredService<NavigationManager>().NavigateTo($"/data/{type}?v={view}");
        }

        return RenderPage<RecordListPage>(p => p.Add(x => x.Type, type));
    }

    private static string[] Names(IRenderedComponent<RecordListPage> cut) =>
        cut.FindAll("tbody td a").Select(a => a.TextContent.Trim()).ToArray();

    private static void SortBy(IRenderedComponent<RecordListPage> cut, string title) =>
        ClickFresh(cut, () => cut.FindAll("th .mud-table-sort-label").First(l => l.TextContent.Trim() == title));

    [Fact]
    public async Task A_type_the_model_does_not_have_is_said()
    {
        await ConsultancyAsync();

        Sees(List("Spaceship"), "This model has no type called Spaceship.");
    }

    [Fact]
    public async Task A_heading_sorts_one_way_then_the_other_and_then_back_and_the_address_keeps_it()
    {
        await ConsultancyAsync();
        var cut = List("Client");
        cut.WaitForAssertion(() => Assert.NotEmpty(Names(cut)));
        var byName = Names(cut);
        var navigation = Services.GetRequiredService<NavigationManager>();

        SortBy(cut, "Name");
        cut.WaitForAssertion(() => Assert.Equal(byName, Names(cut)));
        Assert.Contains("?v=", navigation.Uri);

        SortBy(cut, "Name");
        cut.WaitForAssertion(() => Assert.Equal(byName.Reverse(), Names(cut)));

        SortBy(cut, "Name");
        cut.WaitForAssertion(() => Assert.Equal(byName, Names(cut)));
        Assert.DoesNotContain("?v=", navigation.Uri);
    }

    [Fact]
    public async Task Searching_and_filtering_narrow_the_list_and_a_copied_link_says_so()
    {
        await ConsultancyAsync();
        var cut = List("Project");
        cut.WaitForAssertion(() => Assert.True(Names(cut).Length > 2));
        var status = cut.FindComponents<MudSelect<string>>().First(s => s.Instance.Label == "Status");

        await cut.InvokeAsync(() => status.Instance.ValueChanged.InvokeAsync("live"));
        cut.WaitForAssertion(() => Assert.Contains("Timetable app", Names(cut)));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Booking redesign", Names(cut)));

        ClickFresh(cut, () => cut.Find("button[aria-label='Copy link to this view']"));
        Told("Link copied.");

        var search = cut.FindComponents<MudTextField<string>>().First(f => f.Instance.Label == "Search");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("nothing like this"));
        Sees(cut, "Nothing matches that.");

        var from = cut.FindComponents<MudTextField<string>>().First(f => f.Instance.Label == "Started from");
        await cut.InvokeAsync(() => from.Instance.ValueChanged.InvokeAsync("not a date"));
        Told("must be a date");
        await cut.InvokeAsync(() => from.Instance.ValueChanged.InvokeAsync(" "));
        await cut.InvokeAsync(() => status.Instance.ValueChanged.InvokeAsync(null));
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync(""));
        cut.WaitForAssertion(() => Assert.Contains("Booking redesign", Names(cut)));
    }

    [Fact]
    public async Task A_browser_that_will_not_copy_is_told_where_the_link_is()
    {
        await ConsultancyAsync();
        JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true).SetException(new JSException("denied"));
        var cut = List("Client", new ListState { Search = "a" }.Encode());

        ClickFresh(cut, () => cut.Find("button[aria-label='Copy link to this view']"));

        Told("The link is in the address bar.");
    }

    [Fact]
    public async Task A_link_that_cannot_be_read_leaves_the_list_unfiltered()
    {
        await ConsultancyAsync();

        var cut = List("Client", "not-a-view");

        Told("That link can't be read");
        cut.WaitForAssertion(() => Assert.NotEmpty(Names(cut)));
    }

    [Fact]
    public async Task Every_record_the_list_matches_can_be_labelled_at_once_and_views_can_be_opened()
    {
        await ConsultancyAsync();
        var cut = List("Project");
        cut.WaitForAssertion(() => Assert.NotEmpty(Names(cut)));
        var total = Names(cut).Length;

        Press(cut, $"Label all {total}…");
        Sees(Dialogs, $"Label {total} Project records");
        Press(Dialogs, "Cancel");

        Press(cut, "Views");
        Sees(Dialogs, "Saved views");
    }

    // Stages a file through the import panel and returns the review of it.
    private IRenderedComponent<StagedImportPage> Review(string csv, string file)
    {
        var panel = RenderPage<CsvImportPanel>();
        panel.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(csv, file));
        Sees(panel, $"{file}: ");
        Press(panel, "Check");
        Press(panel, "Review first");
        WaitUntil(() => CurrentPath.StartsWith("/import/review/", StringComparison.Ordinal), $"the review, at {CurrentPath}");
        var batch = long.Parse(CurrentPath.Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture);
        return RenderPage<StagedImportPage>(p => p.Add(x => x.BatchId, batch));
    }

    [Fact]
    public async Task Everything_can_be_left_out_or_put_back_and_the_import_discarded()
    {
        var factory = await ConsultancyAsync();
        var review = Review("id,name\ns1,Made-up Supplies\ns2,Invented Goods\n", "suppliers.csv");
        Sees(review, "2 Supplier records staged, 2 included.");

        Press(review, "Exclude all");
        Sees(review, "0 included.");
        Press(review, "Include all");
        Sees(review, "2 included.");

        Press(review, "Discard");
        Press(Dialogs, "Cancel");
        Sees(review, "2 included.");
        Press(review, "Discard");
        Press(Dialogs, "Discard");

        Told("Import discarded.");
        NavigatedTo("/import-csv");
        await using var db = factory.CreateDbContext();
        Assert.False(await db.Nodes.AnyAsync(n => n.Type == "Supplier"));
        var gone = RenderPage<StagedImportPage>(p => p.Add(x => x.BatchId, long.Parse(review.Instance.BatchId.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture)));
        Sees(gone, "This import has been discarded.");
    }

    [Fact]
    public async Task A_committed_import_says_so_and_cannot_be_committed_again()
    {
        await ConsultancyAsync();
        var review = Review("id,name\ns1,Made-up Supplies\n", "suppliers.csv");
        var batch = review.Instance.BatchId;
        Press(review, "Commit 1");
        Press(Dialogs, "Cancel");
        Press(review, "Commit 1");
        Press(Dialogs, "Commit");
        Told("Added 1.");

        var after = RenderPage<StagedImportPage>(p => p.Add(x => x.BatchId, batch));

        Sees(after, "This import has been committed.");
        Assert.False(HasControl(after, "Discard"));
    }
}
