using Linkbase.Core;
using Linkbase.Core.History;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Tests;

// How the audit trail reads: the line "what changed near here" gives each kind of change, paging a record's history, and the
// masking of a hidden field inside the record of a creation (SEC-2), which holds every value at once.
[Trait("Category", "Database")]
public sealed class HistoryWordingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Resolver(ModelSecurity security, string? user) : IViewerResolver
    {
        private readonly ViewerDirectory _directory = ViewerDirectory.Create(security);

        public async ValueTask<Viewer> ResolveAsync(ModelSecurity _, CancellationToken cancellationToken = default) =>
            await _directory.ResolveAsync(user, cancellationToken);
    }

    private sealed class Factory(string connectionString, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).AddInterceptors(interceptors).Options);
    }

    private async Task<(Factory Owner, string Connection, RecordRepository Records, HistoryRepository History)> ConsultancyAsync()
    {
        var connection = await fixture.CreateModelDatabaseAsync("SELECT 1");
        var owner = new Factory(connection);
        await TestModels.LoadAsync(owner, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        return (owner, connection, new RecordRepository(owner, RecordHooks.None, FieldPolicy.Unrestricted), new HistoryRepository(owner, FieldPolicy.Unrestricted));
    }

    private static readonly ChangeReason Why = new("Made-up reason");

    private static RecordInput Team(string name, string floor) => new(name, new Dictionary<string, string?> { ["floor"] = floor });

    [Fact]
    public async Task Each_kind_of_change_nearby_is_said_in_one_line()
    {
        var (owner, _, records, history) = await ConsultancyAsync();
        var since = DateTimeOffset.UtcNow.AddMinutes(-5);
        var team = $"team:{await records.CreateAsync("Team", null, Team("Made-up team", "1"), Why)}";
        await records.UpdateAsync(team, Team("Renamed team", "2"), Why);
        string person;
        await using (var db = owner.CreateDbContext())
        {
            person = await db.Nodes.Where(n => n.Type == "Person").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
            var old = await db.NodeLinks.Where(l => l.SourceId == person && l.RelType == "MEMBER_OF").Select(l => l.Id).SingleOrDefaultAsync();
            if (old != 0)
            {
                await records.RemoveLinkAsync(old, Why);
            }
        }

        await records.AddLinkAsync(person, "MEMBER_OF", team, null, Why);

        var near = (await history.NearbyAsync(team, since)).Select(n => n.Description).ToList();

        Assert.Contains("Added", near);
        Assert.Contains("Name: Made-up team → Renamed team", near);
        Assert.Contains("Floor: 1 → 2", near);
        Assert.Contains(near, d => d.StartsWith("Linked: ", StringComparison.Ordinal) && d.EndsWith("MEMBER_OF Renamed team", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_changed_or_removed_link_and_a_long_or_emptied_value_are_said()
    {
        var (owner, _, records, history) = await ConsultancyAsync();
        long linkId;
        string person;
        await using (var db = owner.CreateDbContext())
        {
            var link = await db.NodeLinks.Where(l => l.RelType == "WORKS_ON").OrderBy(l => l.Id).FirstAsync();
            (linkId, person) = (link.Id, link.SourceId);
        }

        var since = DateTimeOffset.UtcNow.AddMinutes(-5);
        await records.UpdateLinkAsync(linkId, new Dictionary<string, string?> { ["role"] = new string('x', 200) }, Why);
        await records.UpdateLinkAsync(linkId, new Dictionary<string, string?> { ["role"] = null }, Why);
        await records.RemoveLinkAsync(linkId, Why);

        var near = (await history.NearbyAsync(person, since)).Select(n => n.Description).ToList();

        Assert.Contains(near, d => d.Contains("Role: ", StringComparison.Ordinal) && d.EndsWith("→ (empty)", StringComparison.Ordinal));
        Assert.Contains(near, d => d.EndsWith(new string('x', 80) + "…", StringComparison.Ordinal));
        Assert.Contains(near, d => d.StartsWith("Unlinked: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_records_history_pages_by_the_time_of_the_last_entry_shown()
    {
        var (_, _, records, history) = await ConsultancyAsync();
        var team = $"team:{await records.CreateAsync("Team", null, Team("Made-up team", "1"), Why)}";
        await records.UpdateAsync(team, Team("Made-up team", "2"), Why);

        var all = await history.ForRecordAsync(team);
        var older = await history.ForRecordAsync(team, all[0].When);

        Assert.Equal(2, all.Count);
        Assert.Equal(all[1].ChangeSetId, Assert.Single(older).ChangeSetId);
    }

    [Fact]
    public async Task A_hidden_field_is_taken_out_of_the_record_of_a_creation()
    {
        var (owner, connection, records, _) = await ConsultancyAsync();
        var security = (await new LabelRepository(owner).SettingsAsync())!;
        var key = await records.CreateAsync("Project", null, new RecordInput("Made-up project", new Dictionary<string, string?> { ["status"] = "active", ["budget"] = "76543" }), Why);
        await using (var db = owner.CreateDbContext())
        {
            await RowSecurity.EnableAsync(db);
        }

        async Task<HistoryChange> CreationSeenByAsync(string user)
        {
            var state = new RowSecurityState(TimeProvider.System);
            var resolver = new Resolver(security, user);
            var history = new HistoryRepository(new Factory(connection, new ViewerConnectionInterceptor(state, resolver)), new FieldPolicy(state, resolver));
            return Assert.Single((await history.ForRecordAsync($"project:{key}")).SelectMany(e => e.Changes), c => c.Op == ChangeOp.Create);
        }

        Assert.Contains("76543", (await CreationSeenByAsync("sam.partner")).NewValue);
        var masked = await CreationSeenByAsync("ava.lindqvist");
        Assert.DoesNotContain("76543", masked.NewValue);
        Assert.Contains("Made-up project", masked.NewValue);
    }
}
