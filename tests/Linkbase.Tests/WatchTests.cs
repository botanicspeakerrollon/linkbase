using System.Text.Json.Nodes;
using Linkbase.Core;
using Linkbase.Core.Hooks;
using Linkbase.Core.History;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Core.Watching;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Linkbase.Tests;

// Watching records (INT-5): each person has their own watches and notifications, the watch hook writes one notification per
// watcher and change, and a repeated delivery adds nothing. See docs/history/watch-notifications-plan.md.
[Trait("Category", "Database")]
public sealed class WatchTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private static readonly string Example = RepoPaths.Resolve("models/consultancy/model.json");
    private readonly List<string> _files = [];

    public void Dispose()
    {
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }

    private sealed class Who(string? id) : ICurrentUserAccessor
    {
        public string? Id { get; set; } = id;

        public ValueTask<CurrentUser> GetAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(new CurrentUser(Id));
    }

    // Keeps what the dispatcher hands over, so a test can deliver the same events twice.
    private sealed class Capture(IChangeHook inner) : IChangeHook
    {
        public List<ChangeNotice> Seen { get; } = [];

        public async Task HandleAsync(IReadOnlyList<ChangeNotice> notices, CancellationToken cancellationToken)
        {
            Seen.AddRange(notices);
            await inner.HandleAsync(notices, cancellationToken);
        }
    }

    private sealed class World
    {
        public required ModelFactory Factory { get; init; }
        public required RecordRepository Records { get; init; }
        public required Who Who { get; init; }
        public required WatchRepository Watches { get; init; }
        public required Capture Hook { get; init; }
        public required ChangeDispatcher Dispatcher { get; init; }

        public Task<int> DispatchAsync() => Dispatcher.DispatchOnceAsync(default);
    }

    private async Task<World> LoadAsync()
    {
        var model = JsonNode.Parse(File.ReadAllText(Example), documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        model["folder"] = Path.GetDirectoryName(Example);
        var path = Path.Combine(Path.GetTempPath(), $"linkbase-watch-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, model.ToJsonString());
        _files.Add(path);
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(path, TextWriter.Null);

        var who = new Who("sam.partner");
        var capture = new Capture(new WatchChangeHook(_ => factory.CreateDbContext()));
        var dispatcher = new ChangeDispatcher([new ConfiguredHook(WatchChangeHook.Key, [], 100, capture)], () => ["m"], _ => factory.CreateDbContext(), NullLogger.Instance);
        await dispatcher.DispatchOnceAsync(default);
        return new World
        {
            Factory = factory,
            Records = new RecordRepository(factory, RecordHooks.None, FieldPolicy.Unrestricted),
            Who = who,
            Watches = new WatchRepository(factory, who, FieldPolicy.Unrestricted, TimeProvider.System),
            Hook = capture,
            Dispatcher = dispatcher,
        };
    }

    // Made and dispatched before anyone watches, so a test sees only what happens after.
    private static async Task CreateAsync(World world, string key)
    {
        await world.Records.CreateAsync("Person", key, TestModels.Person($"Person {key}", []), new ChangeReason("Hired"));
        await world.DispatchAsync();
    }

    [Fact]
    public async Task A_watcher_is_told_of_an_edit_and_nobody_else_is()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");
        world.Who.Id = "ava.lindqvist";
        Assert.False(await world.Watches.IsWatchingAsync("person:z1"));
        world.Who.Id = "sam.partner";

        await world.Records.UpdateAsync("person:z1", TestModels.Person("Person z1 renamed", new() { ["title"] = "Lead" }), new ChangeReason("Promoted"));
        await world.DispatchAsync();

        var notice = Assert.Single(await world.Watches.NoticesAsync());
        Assert.Equal("person:z1", notice.NodeId);
        Assert.Equal(ChangeOp.Update, notice.Op);
        Assert.Equal("node", notice.Kind);
        Assert.False(notice.Read);
        Assert.Equal(1, await world.Watches.UnreadCountAsync());

        world.Who.Id = "ava.lindqvist";
        Assert.Empty(await world.Watches.NoticesAsync());
        Assert.Equal(0, await world.Watches.UnreadCountAsync());
    }

    [Fact]
    public async Task Two_people_watching_the_same_record_each_have_their_own_list_and_reading_one_leaves_the_other_unread()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");
        world.Who.Id = "ava.lindqvist";
        await world.Watches.WatchAsync("person:z1");

        await world.Records.UpdateAsync("person:z1", TestModels.Person("Renamed", []), new ChangeReason("Renamed"));
        await world.DispatchAsync();

        var ava = Assert.Single(await world.Watches.NoticesAsync());
        await world.Watches.MarkReadAsync(ava.Id);
        Assert.Equal(0, await world.Watches.UnreadCountAsync());

        world.Who.Id = "sam.partner";
        Assert.Equal(1, await world.Watches.UnreadCountAsync());
        // Marking someone else's notification read does nothing.
        await world.Watches.MarkReadAsync(ava.Id);
        Assert.Equal(1, await world.Watches.UnreadCountAsync());
    }

    [Fact]
    public async Task A_link_is_told_to_the_watchers_of_either_end()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");
        await world.Watches.WatchAsync("team:t1");

        await world.Records.AddLinkAsync("person:z1", "MEMBER_OF", "team:t1", null, new ChangeReason("Joined"));
        await world.DispatchAsync();

        var notices = await world.Watches.NoticesAsync();
        Assert.Equal(2, notices.Count);
        Assert.All(notices, n => Assert.Equal("link", n.Kind));
        Assert.All(notices, n => Assert.Equal("MEMBER_OF", n.Rel));
        Assert.Equivalent(new[] { "person:z1", "team:t1" }, notices.Select(n => n.NodeId));
    }

    [Fact]
    public async Task A_deleted_record_is_reported_and_its_watch_is_kept()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");

        await world.Records.DeleteAsync("person:z1", new ChangeReason("Left"));
        await world.DispatchAsync();

        var notice = Assert.Single(await world.Watches.NoticesAsync());
        Assert.Equal(ChangeOp.Delete, notice.Op);
        Assert.True(notice.Deleted);
        Assert.Empty(await world.Watches.WatchesAsync());
    }

    [Fact]
    public async Task Delivering_the_same_events_again_adds_nothing()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");
        await world.Records.UpdateAsync("person:z1", TestModels.Person("Renamed", []), new ChangeReason("Renamed"));
        await world.DispatchAsync();

        await new WatchChangeHook(_ => world.Factory.CreateDbContext()).HandleAsync([world.Hook.Seen[^1]], default);

        Assert.Single(await world.Watches.NoticesAsync());
    }

    [Fact]
    public async Task Watching_twice_is_one_watch_and_unwatching_stops_the_notices()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");
        await world.Watches.WatchAsync("person:z1");
        Assert.Single(await world.Watches.WatchesAsync());

        await world.Watches.UnwatchAsync("person:z1");
        Assert.False(await world.Watches.IsWatchingAsync("person:z1"));
        await world.Records.UpdateAsync("person:z1", TestModels.Person("Renamed", []), new ChangeReason("Renamed"));
        await world.DispatchAsync();
        Assert.Empty(await world.Watches.NoticesAsync());
    }

    [Fact]
    public async Task Someone_not_signed_in_cannot_watch()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        world.Who.Id = null;

        Assert.False(await world.Watches.CanWatchAsync());
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => world.Watches.WatchAsync("person:z1"));
        Assert.Empty(await world.Watches.NoticesAsync());
    }

    [Fact]
    public async Task A_record_that_does_not_exist_cannot_be_watched()
    {
        var world = await LoadAsync();
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => world.Watches.WatchAsync("person:nobody"));
    }

    [Fact]
    public async Task The_console_hook_writes_one_line_per_watcher_with_ids_and_no_values()
    {
        var world = await LoadAsync();
        await CreateAsync(world, "z1");
        await world.Watches.WatchAsync("person:z1");
        world.Who.Id = "ava.lindqvist";
        await world.Watches.WatchAsync("person:z1");

        var output = new StringWriter();
        var dispatcher = new ChangeDispatcher(
            [new ConfiguredHook("tell", [], 100, new WatchConsoleHook("tell", _ => world.Factory.CreateDbContext(), output))],
            () => ["m"], _ => world.Factory.CreateDbContext(), NullLogger.Instance);
        await dispatcher.DispatchOnceAsync(default);
        await world.Records.UpdateAsync("person:z1", TestModels.Person("Secret Name", new() { ["title"] = "Hidden" }), new ChangeReason("Renamed"));
        await dispatcher.DispatchOnceAsync(default);

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.Contains("notify sam.partner about person:z1", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("notify ava.lindqvist about person:z1", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Secret", StringComparison.Ordinal) || l.Contains("Hidden", StringComparison.Ordinal));
    }

    private sealed class Resolver(ModelSecurity security, string? user) : IViewerResolver
    {
        private readonly ViewerDirectory _directory = ViewerDirectory.Create(security);

        public async ValueTask<Viewer> ResolveAsync(ModelSecurity _, CancellationToken cancellationToken = default) =>
            await _directory.ResolveAsync(user, cancellationToken);
    }

    private sealed class SecureFactory(string connectionString, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).AddInterceptors(interceptors).Options);
    }

    [Fact]
    public async Task Row_security_stops_a_person_watching_or_hearing_of_a_record_they_cannot_see()
    {
        // In the consultancy model project pr2 is seen by sam.partner and ava.lindqvist but not guest, who sees only pr1.
        var connectionString = await fixture.CreateModelDatabaseAsync("SELECT 1");
        var plain = new SecureFactory(connectionString);
        await TestModels.LoadAsync(plain, Example, TextWriter.Null);
        var security = await new LabelRepository(plain).SettingsAsync() ?? throw new InvalidOperationException("The consultancy model has security.");
        await using (var owner = plain.CreateDbContext())
        {
            await RowSecurity.EnableAsync(owner);
        }

        WatchRepository For(string user) => new(
            new SecureFactory(connectionString, new ViewerConnectionInterceptor(new RowSecurityState(TimeProvider.System), new Resolver(security, user))),
            new Who(user), FieldPolicy.Unrestricted, TimeProvider.System);

        await For("sam.partner").WatchAsync("project:pr2");
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => For("guest").WatchAsync("project:pr2"));
        Assert.False(await For("guest").IsWatchingAsync("project:pr2"));

        // A notification written for guest anyway (a watch made before a label changed, say) is neither listed nor counted.
        await using (var owner = plain.CreateDbContext())
        {
            await owner.Database.ExecuteSqlRawAsync(
                "INSERT INTO watch (user_id, node_id) VALUES ('guest', 'project:pr2');"
                + "INSERT INTO watch_notification (user_id, node_id, change_event_id, ordinal, kind, op, fields) VALUES ('guest', 'project:pr2', 1, 0, 'node', 'update', 'name');"
                + "INSERT INTO watch_notification (user_id, node_id, change_event_id, ordinal, kind, op, fields) VALUES ('sam.partner', 'project:pr2', 1, 0, 'node', 'update', 'name')");
        }

        Assert.Empty(await For("guest").NoticesAsync());
        Assert.Equal(0, await For("guest").UnreadCountAsync());
        Assert.Empty(await For("guest").WatchesAsync());
        Assert.Single(await For("sam.partner").NoticesAsync());
        Assert.Equal(1, await For("sam.partner").UnreadCountAsync());
    }
}
