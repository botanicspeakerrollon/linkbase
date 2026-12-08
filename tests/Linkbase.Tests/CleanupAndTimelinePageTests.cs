using Bunit;
using Linkbase.Components.Layout;
using Linkbase.Core.Cleanup;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Staging;
using Linkbase.Core.Timeline;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// The Cleanup and Timeline pages over small made-up models: what they say when there is nothing to show, moving about by key,
// and merging where the model keeps no history.
[Trait("Category", "Database")]
public sealed class CleanupAndTimelinePageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> OpenAsync(string csv, string fields = "", string history = "")
    {
        var folder = Path.Combine(Path.GetTempPath(), $"small-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "kit.csv"), csv);
        await File.WriteAllTextAsync(Path.Combine(folder, "model.json"), $$"""
            { "name": "T",{{history}}
              "types": [ { "name": "Kit", "source": { "file": "kit.csv", "key": "id", "name": "name" }, "fields": [ {{fields}} ] } ] }
            """);
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(Path.Combine(folder, "model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(sp => sp.GetRequiredService<RecordRepository>());
        Services.AddSingleton<CleanupRepository>();
        Services.AddSingleton<TimelineRepository>();
        return factory;
    }

    private static Task KeyAsync(IRenderedComponent<CleanupPage> cut, string key) =>
        cut.InvokeAsync(() => cut.FindComponent<PageHotkeys>().Instance.OnHotkey(key));

    [Fact]
    public async Task Each_cleanup_tab_is_reached_by_its_key_and_says_when_it_has_nothing_or_what_is_missing()
    {
        var factory = await OpenAsync("id,name,size\nk1,Rope,60\n", """{ "key": "size", "type": "number", "required": true }""");
        var cut = RenderPage<CleanupPage>();
        Sees(cut, "No records share a name.");

        await KeyAsync(cut, "u");
        Sees(cut, "Rope");

        await KeyAsync(cut, "m");
        Sees(cut, "Nothing required is missing.");

        // A value taken away behind the app's back shows up when the page is asked to look again.
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE node SET props = '{{}}'::jsonb");
        }

        await KeyAsync(cut, "r");
        Sees(cut, "What is missing");
        Sees(cut, "Rope");

        await KeyAsync(cut, "d");
        Sees(cut, "No records share a name.");
    }

    [Fact]
    public async Task Without_history_a_merge_is_confirmed_with_a_plain_question_and_cancel_keeps_both()
    {
        var factory = await OpenAsync("id,name\nk1,Rope\nk2,ROPE\n", history: """ "history": { "record": false },""");
        var cut = RenderPage<CleanupPage>();

        Press(cut, "Merge 1 into the one kept");
        Sees(Dialogs, "Folds 1 record into");
        Press(Dialogs, "Cancel");
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(2, await db.Nodes.CountAsync());
        }

        // Keep the second instead of the one offered.
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("input[type=radio]").Count));
        cut.FindAll("input[type=radio]")[1].Change(true);
        Press(cut, "Merge 1 into the one kept");
        Press(Dialogs, "Merge");

        Told("Merged 1 into");
        Sees(cut, "No records share a name.");
        await using var after = factory.CreateDbContext();
        Assert.Single(await after.Nodes.ToListAsync());
    }

    [Fact]
    public async Task A_model_with_no_dates_has_no_timeline()
    {
        await OpenAsync("id,name\nk1,Rope\n");

        var cut = RenderPage<TimelinePage>();

        Sees(cut, "This model has no date fields to draw a timeline from.");
    }

    [Fact]
    public async Task Choosing_a_month_shows_only_that_month_and_undated_records_are_counted()
    {
        await OpenAsync(
            "id,name,bought\nk1,Rope,2025-03-04\nk2,Nuts,2025-05-20\nk3,Slings,\n",
            """{ "key": "bought", "type": "date" }""");

        var cut = RenderPage<TimelinePage>();

        Sees(cut, "March 2025");
        Sees(cut, "with no bought");
        Sees(cut, "Nuts");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.timeline-month")));
        ClickFresh(cut, () => cut.FindAll("button.timeline-month").First(b => b.GetAttribute("title")!.StartsWith("2025-03", StringComparison.Ordinal)));

        Sees(cut, "Rope");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Nuts", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_review_of_an_import_that_does_not_exist_says_so()
    {
        await OpenAsync("id,name\nk1,Rope\n");
        Services.AddSingleton<ImportStagingService>();

        var cut = RenderPage<StagedImportPage>(p => p.Add(x => x.BatchId, 4040L));

        Sees(cut, "There's no such import.");
        Sees(cut, "Back to imports");
    }
}
