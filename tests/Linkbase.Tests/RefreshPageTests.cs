using Bunit;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Refresh;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// The Refresh page, and a refreshed field on the record page (INT-7): a model with one field that refreshes, and the rows the
// runner would have written, put in by hand so no source is asked.
[Trait("Category", "Database")]
public sealed class RefreshPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<(ModelFactory Factory, string NodeId)> OpenAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"refresh-page-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "svc.csv"), "id,name,monitored,is_running\ns1,Billing,true,true\ns2,Search,true,\n");
        File.WriteAllText(Path.Combine(folder, "model.json"), """
            { "name": "T",
              "types": [ { "name": "Svc", "source": { "file": "svc.csv", "key": "id", "name": "name" },
                "fields": [ { "key": "monitored", "type": "boolean" },
                  { "key": "is_running", "type": "boolean", "refresh": {
                    "source": "apm", "request": "health", "with": { "id": "{key}" }, "every": "1m",
                    "select": { "field": "monitored", "equals": "true" } } } ] } ] }
            """);
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(Path.Combine(folder, "model.json"), TextWriter.Null);
        await using var db = factory.CreateDbContext();
        var billing = await db.Nodes.Where(n => n.Key == "s1").Select(n => n.Id).SingleAsync();
        var search = await db.Nodes.Where(n => n.Key == "s2").Select(n => n.Id).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        db.RefreshStates.Add(new RefreshState { NodeId = billing, FieldKey = "is_running", NextDueAt = now.AddMinutes(1), LastCheckedAt = now.AddMinutes(-3), Status = RefreshStatus.Ok, SourceUrl = "https://apm.example/v1/services/s1/health" });
        db.RefreshStates.Add(new RefreshState { NodeId = search, FieldKey = "is_running", NextDueAt = now.AddMinutes(-1), LastCheckedAt = now.AddMinutes(-9), Status = RefreshStatus.Failed, Failures = 2, Detail = "the source answered 503" });
        await db.SaveChangesAsync();

        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(sp => sp.GetRequiredService<RecordRepository>());
        Services.AddSingleton<RefreshRepository>();
        return (factory, billing);
    }

    [Fact]
    public async Task The_page_counts_each_status_and_warns_about_a_source_that_is_not_configured()
    {
        await OpenAsync();
        var cut = RenderPage<RefreshPage>();

        Sees(cut, "Svc.is_running");
        Sees(cut, "Every 1m");
        Sees(cut, "isn't configured");
        var cells = cut.FindAll(".refresh-definition tbody td").Select(c => c.TextContent.Trim()).ToList();
        Assert.Equal(["2", "1", "0", "1", "0", "0", "1"], cells.Take(7));
        Assert.True(cut.Find(".refresh-definition button").HasAttribute("disabled"));
    }

    [Fact]
    public async Task A_refreshed_field_is_not_editable_and_the_record_says_when_it_was_checked()
    {
        await OpenAsync();
        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Svc").Add(x => x.Key, "s1"));

        Sees(cut, "checked 3 min ago from apm.example");
        var type = await Services.GetRequiredService<RecordRepository>().TypeAsync("Svc");
        Assert.DoesNotContain(type!.Editable, f => f.Key == "is_running");
        Assert.Contains(type.Editable, f => f.Key == "monitored");
    }

    private sealed class SignedIn(CurrentUser user) : ICurrentUserAccessor
    {
        public ValueTask<CurrentUser> GetAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(user);
    }

    private static AdminAccess Access(string group) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Admin:Claim"] = "groups",
            ["Auth:Admin:Values"] = "owners",
        }).Build(), new SignedIn(new CurrentUser("sam", [KeyValuePair.Create("groups", group)])));

    [Fact]
    public async Task Someone_who_is_not_an_administrator_sees_no_counts_and_cannot_refresh()
    {
        await OpenAsync();
        Services.AddSingleton(Access("staff"));

        var cut = RenderPage<RefreshPage>();

        Sees(cut, "Only an administrator can do that.");
        Assert.Empty(cut.FindAll(".refresh-definition"));
        var refused = await Assert.ThrowsAsync<LinkbaseValidationException>(() => Services.GetRequiredService<RefreshRepository>().RefreshNowAsync("is_running"));
        Assert.Equal(AdminAccess.RefusedMessage, refused.Message);
    }

    [Fact]
    public async Task An_administrator_sees_the_counts()
    {
        await OpenAsync();
        Services.AddSingleton(Access("owners"));

        var cut = RenderPage<RefreshPage>();

        Sees(cut, "Svc.is_running");
    }

    private sealed class Viewing(ModelSecurity security, string user) : IViewerResolver
    {
        public async ValueTask<Viewer> ResolveAsync(ModelSecurity _, CancellationToken cancellationToken = default) =>
            await ViewerDirectory.Create(security).ResolveAsync(user, cancellationToken);
    }

    private sealed class Secured(string connectionString, ViewerConnectionInterceptor viewer) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).AddInterceptors(viewer).Options);
    }

    // The viewer is an administrator whatever they may see. The page must tell them no more than the rest of the app does: here,
    // how many projects there are.
    [Theory]
    [InlineData("ava.lindqvist")]
    [InlineData("sam.partner")]
    public async Task The_counts_cover_only_records_and_fields_the_administrator_may_see(string user)
    {
        var (owner, connection, security) = await ConsultancyWithRefreshedBudgetAsync();
        List<string> projects;
        await using (var db = owner.CreateDbContext())
        {
            projects = await db.Nodes.Where(n => n.Type == "Project").Select(n => n.Id).ToListAsync();
            var now = DateTimeOffset.UtcNow;
            db.RefreshStates.AddRange(projects.Select(id => new RefreshState { NodeId = id, FieldKey = "budget", NextDueAt = now, LastCheckedAt = now, Status = RefreshStatus.Ok }));
            await db.SaveChangesAsync();
            await RowSecurity.EnableAsync(db);
        }

        var factory = Open(connection, security, user);
        int visible;
        bool seesBudget;
        await using (var db = factory.CreateDbContext())
        {
            visible = await db.Nodes.CountAsync(n => n.Type == "Project");
            var hidden = await Services.GetRequiredService<FieldPolicy>().HiddenAsync(db);
            seesBudget = !hidden.IsHidden("Project", "budget");
        }

        var definitions = await Services.GetRequiredService<RefreshRepository>().DefinitionsAsync();

        if (!seesBudget)
        {
            Assert.Empty(definitions);
            return;
        }

        Assert.Equal(visible, Assert.Single(definitions).Records);

        // The command has no viewer and counts them all.
        await using var everything = owner.CreateDbContext();
        Assert.Equal(projects.Count, Assert.Single(await Services.GetRequiredService<RefreshRepository>().DefinitionsAsync(everything)).Records);
    }

    // The consultancy model with its budget, which only the confidential see, refreshed from a source. Loaded as the owner;
    // the caller adds its rows and turns row security on.
    private async Task<(ModelFactory Owner, string Connection, ModelSecurity Security)> ConsultancyWithRefreshedBudgetAsync()
    {
        var from = Path.GetDirectoryName(RepoPaths.Resolve("models/consultancy/model.json"))!;
        var folder = Path.Combine(Path.GetTempPath(), $"refresh-masked-{Guid.NewGuid():N}");
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(folder, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(folder, "model.json");
        var text = File.ReadAllText(path);
        const string budget = "\"key\": \"budget\", \"type\": \"number\",";
        Assert.Contains(budget, text);
        File.WriteAllText(path, text.Replace(budget, budget + " \"refresh\": { \"source\": \"apm\", \"request\": \"budget\", \"every\": \"1d\" },"));

        var connection = await Fixture.CreateModelDatabaseAsync("SELECT 1");
        var owner = new ModelFactory(connection);
        await TestModels.LoadAsync(owner, path, TextWriter.Null);
        return (owner, connection, (await new LabelRepository(owner).SettingsAsync())!);
    }

    // The app's services as one person sees them: their connections run under row security and their fields are masked.
    private Secured Open(string connection, ModelSecurity security, string user)
    {
        var state = new RowSecurityState(TimeProvider.System);
        var resolver = new Viewing(security, user);
        var factory = new Secured(connection, new ViewerConnectionInterceptor(state, resolver));
        Services.AddSingleton<IViewerResolver>(resolver);
        Services.AddSingleton(new FieldPolicy(state, resolver));
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(sp => sp.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<Linkbase.Core.History.HistoryRepository>();
        Services.AddSingleton<LabelRepository>();
        Services.AddSingleton<RefreshRepository>();
        return factory;
    }

    [Theory]
    [InlineData("ava.lindqvist", false)]
    [InlineData("sam.partner", true)]
    public async Task The_note_on_a_refreshed_field_is_only_for_someone_who_may_see_the_field(string user, bool sees)
    {
        var (owner, connection, security) = await ConsultancyWithRefreshedBudgetAsync();
        await using (var db = owner.CreateDbContext())
        {
            var now = DateTimeOffset.UtcNow;
            db.RefreshStates.Add(new RefreshState { NodeId = "project:pr2", FieldKey = "budget", NextDueAt = now, LastCheckedAt = now.AddMinutes(-3), Status = RefreshStatus.Failed, Failures = 1, Detail = "the source answered 503" });
            await db.SaveChangesAsync();
            await RowSecurity.EnableAsync(db);
        }

        Open(connection, security, user);
        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Project").Add(x => x.Key, "pr2"));

        Sees(cut, "Harbourline");
        if (sees)
        {
            Sees(cut, "the source answered 503");
        }
        else
        {
            Assert.DoesNotContain("the source answered 503", cut.Markup);
        }
    }

    [Theory]
    [InlineData("https://apm.example/v1/services/s1/health", "apm.example")]
    [InlineData("replay:/v1/services/s1/health", "a replay file")]
    [InlineData("replay:models/archimate/apm/replay.csv", "a replay file")]
    [InlineData(null, null)]
    public void The_record_page_names_where_a_value_came_from(string? url, string? name) =>
        Assert.Equal(name, RefreshRepository.SourceName(url));

    [Fact]
    public async Task A_failed_check_says_the_value_may_be_out_of_date()
    {
        await OpenAsync();
        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Svc").Add(x => x.Key, "s2"));

        Sees(cut, "the last check failed (the source answered 503), so this may be out of date");
    }
}
