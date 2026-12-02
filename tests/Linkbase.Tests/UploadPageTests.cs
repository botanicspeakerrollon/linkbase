using Bunit;
using Linkbase.Core;
using Linkbase.Core.Records;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// Attaching a file from a record's own page (INT-6). What is kept where is tried in UploadTests.
[Trait("Category", "Database")]
public sealed class UploadPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task ConsultancyAsync(bool storeInDatabase)
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<Linkbase.Core.History.HistoryRepository>();
        Services.AddSingleton<Linkbase.Core.Security.LabelRepository>();
        Services.BuildServiceProvider().GetRequiredService<IConfiguration>()["Upload:Store:Database"] = storeInDatabase ? "true" : "false";
    }

    [Fact]
    public async Task With_nowhere_to_keep_files_a_record_offers_no_attach_button()
    {
        await ConsultancyAsync(storeInDatabase: false);

        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Project").Add(x => x.Key, "pr2"));

        Sees(cut, "Edit");
        Assert.DoesNotContain("Attach a file", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Where_files_can_be_kept_a_record_offers_the_attach_panel_and_it_does_not_attach_without_a_file()
    {
        await ConsultancyAsync(storeInDatabase: true);

        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Project").Add(x => x.Key, "pr2"));

        Press(cut, "Attach a file");
        Sees(cut, "Choose a file");
        Assert.True(cut.Find("#attach-panel").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Attach").HasAttribute("disabled"));
    }
}
