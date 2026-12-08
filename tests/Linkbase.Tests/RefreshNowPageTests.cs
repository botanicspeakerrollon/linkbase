using Bunit;
using Linkbase.Components.Layout;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Refresh;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;

namespace Linkbase.Tests;

// Refresh now on the Refresh page, by button and by key (INT-7), with a source that is configured but never reached.
[Trait("Category", "Database")]
public sealed class RefreshNowPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    // Answers to the model file's source, so the page offers Refresh now, and never gets as far as a connection.
    private sealed class NeverAnswers : IRefreshSourceKind
    {
        public string Id => HttpJsonSourceKind.KindId;
        public IEnumerable<string> Problems(RefreshSource source, ModelRefresh refresh) => [];

        public Task<RefreshAnswer> FetchAsync(RefreshRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test asks no source.");
    }

    private async Task<ModelFactory> OpenAsync(string refresh)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"refresh-now-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "svc.csv"), "id,name,is_running\ns1,Billing,\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "model.json"), $$"""
            { "name": "T",
              "types": [ { "name": "Svc", "source": { "file": "svc.csv", "key": "id", "name": "name" },
                "fields": [ { "key": "is_running", "type": "boolean"{{refresh}} } ] } ] }
            """);
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(Path.Combine(folder, "model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton(new RefreshSources(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:BaseUrl"] = "https://apm.test",
        }).Build()));
        Services.AddSingleton(sp => new RefreshCoordinator(
            sp.GetRequiredService<ModelCatalog>(), sp.GetRequiredService<RefreshSources>(), [new NeverAnswers()], TimeProvider.System,
            NullLogger<RefreshCoordinator>.Instance));
        Services.AddSingleton<RefreshRepository>();
        return factory;
    }

    private const string Hourly = """, "refresh": { "source": "apm", "request": "health", "every": "1h" }""";

    private static Task KeyAsync(IRenderedComponent<Linkbase.Core.Refresh.RefreshPage> cut, string key) =>
        cut.InvokeAsync(() => cut.FindComponent<PageHotkeys>().Instance.OnHotkey(key));

    [Fact]
    public async Task A_model_with_nothing_refreshed_says_so()
    {
        await OpenAsync("");

        var cut = RenderPage<Linkbase.Core.Refresh.RefreshPage>();

        Sees(cut, "No field of this model that you can see refreshes from a source.");
    }

    [Fact]
    public async Task N_asks_for_the_only_field_and_r_reads_the_counts_again()
    {
        var factory = await OpenAsync(Hourly);
        var cut = RenderPage<Linkbase.Core.Refresh.RefreshPage>();
        Sees(cut, "Svc.is_running");
        Sees(cut, "never");

        await KeyAsync(cut, "n");
        Told("Asking every record for Svc.is_running.");

        await using (var db = factory.CreateDbContext())
        {
            var node = await db.Nodes.Select(n => n.Id).SingleAsync();
            await db.RefreshStates.Where(s => s.NodeId == node).ExecuteDeleteAsync();
            db.RefreshStates.Add(new RefreshState { NodeId = node, FieldKey = "is_running", NextDueAt = DateTimeOffset.UtcNow.AddHours(1), LastCheckedAt = DateTimeOffset.UtcNow, Status = RefreshStatus.Skipped });
            await db.SaveChangesAsync();
        }

        await KeyAsync(cut, "r");
        cut.WaitForAssertion(() => Assert.Equal("1", cut.FindAll(".refresh-definition tbody td")[2].TextContent.Trim()));
    }
}
