using Bunit;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Staging;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// Reviewing an import that holds records and links, says what it left out, takes a label, and has been settled elsewhere
// while the page was open. The names are made up.
[Trait("Category", "Database")]
public sealed class StagedReviewDetailTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private ImportStagingService Staging => Services.GetRequiredService<ImportStagingService>();

    private async Task<(long Batch, IRenderedComponent<StagedImportPage> Page)> OpenAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<Linkbase.Core.Security.LabelRepository>();
        Services.AddSingleton<ImportStagingService>();

        string person;
        await using (var db = factory.CreateDbContext())
        {
            person = await db.Nodes.Where(n => n.Type == "Person").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
        }

        var request = new StagingRequest("csv", "made-up.csv", "Client records and links", ModelChanges.None, 2, 3, ["One row had no name."])
        {
            UpdateExisting = true,
            Updating = 1,
        };
        var client = new StagedRecord("Client", "made-up-1", "Invented Holdings", "{}");
        var project = new StagedRecord("Project", "made-up-2", "Imaginary Rollout", "{}");
        var batch = await Staging.StageAsync(request, [client, project], [new StagedLink("Person", "WORKS_ON", person, "Project", project.Id)]);
        var page = RenderPage<StagedImportPage>(p => p.Add(x => x.BatchId, batch));
        Sees(page, "Review made-up.csv");
        return (batch, page);
    }

    private static MudSelect<StagedKind?> Show(IRenderedComponent<StagedImportPage> page) =>
        page.FindComponent<MudSelect<StagedKind?>>().Instance;

    [Fact]
    public async Task What_was_left_out_is_said_and_the_list_can_be_narrowed_to_records_or_links()
    {
        var (_, page) = await OpenAsync();

        Sees(page, "1 of them update records already here.");
        Sees(page, "2 already here, left as they are.");
        Sees(page, "3 skipped.");
        Sees(page, "One row had no name.");
        Sees(page, "Invented Holdings");
        Assert.Equal(["All", "Records", "Links"], new StagedKind?[] { null, StagedKind.Record, StagedKind.Link }.Select(k => Show(page).ToStringFunc!(k)!));

        await page.InvokeAsync(() => Show(page).ValueChanged.InvokeAsync(StagedKind.Link));
        DoesNotSee(page, "Invented Holdings");
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));

        // Excluding all while only links are shown leaves the records in.
        Press(page, "Exclude all");
        Sees(page, "2 included.");

        await page.InvokeAsync(() => Show(page).ValueChanged.InvokeAsync(StagedKind.Record));
        Sees(page, "Invented Holdings");
    }

    [Fact]
    public async Task A_label_chosen_on_the_review_is_kept_with_the_import_and_said_before_committing()
    {
        var (batch, page) = await OpenAsync();
        Sees(page, "Sensitivity");
        var level = page.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == "Sensitivity").Instance;

        await page.InvokeAsync(() => level.ValueChanged.InvokeAsync("internal"));

        // The page saves it before the callback returns.
        Assert.Equal("internal", (await Staging.GetAsync(batch))!.Label?.Level);
        Press(page, "Commit 3");
        Sees(Dialogs, "What is added is labelled");
        Sees(Dialogs, "puts back the values it changed");
        Press(Dialogs, "Cancel");
    }

    // Two tests, because the snackbar shows the same message only once.
    [Fact]
    public async Task What_is_included_cannot_be_changed_on_an_import_discarded_elsewhere()
    {
        var (batch, page) = await OpenAsync();
        await Staging.DiscardAsync(batch);

        Press(page, "Exclude all");

        Told("already been committed or discarded");
    }

    [Fact]
    public async Task An_import_discarded_elsewhere_is_not_committed()
    {
        var (batch, page) = await OpenAsync();
        await Staging.DiscardAsync(batch);

        Press(page, "Commit 3");
        ClickFresh(Dialogs, () => Control(Dialogs, "Commit"));

        WaitUntil(() => Snackbar.ShownSnackbars.Any(s => s.Severity == Severity.Warning), "the refusal");
        Assert.Equal(ImportStatus.Undone, (await Staging.GetAsync(batch))!.Status);
    }
}
