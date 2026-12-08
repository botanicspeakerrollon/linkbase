using System.Text.Json.Nodes;
using Linkbase.Core.Models;
using Linkbase.Core.Refresh;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Linkbase.Tests;

// The property refresh runner (INT-7) against a real database, with a scripted source in place of HTTP.
[Trait("Category", "Database")]
public sealed class PropertyRefreshRunnerTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Answers from a dictionary of record key to answer; anything not in it is a 404.
    private sealed class Script : IRefreshSourceKind
    {
        public Dictionary<string, RefreshAnswer> Answers { get; } = [];
        public List<string> Asked { get; } = [];
        public string Id => HttpJsonSourceKind.KindId;
        public IEnumerable<string> Problems(RefreshSource source, ModelRefresh refresh) => [];

        // What a call waits for before answering, and the most calls that were waiting at once.
        public Func<Task> Hold { get; set; } = () => Task.CompletedTask;
        public int MostAtOnce { get; private set; }
        private int _waiting;

        public async Task<RefreshAnswer> FetchAsync(RefreshRequest request, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(request.Key);
                MostAtOnce = Math.Max(MostAtOnce, ++_waiting);
            }

            await Hold();
            lock (Asked)
            {
                _waiting--;
            }

            return Answers.GetValueOrDefault(request.Key) ?? new RefreshAnswer(RefreshAnswerKind.Permanent, null, "the source has nothing for this record (404)", "http://apm.test/x");
        }
    }

    private static RefreshAnswer Up(bool value) => new(RefreshAnswerKind.Value, JsonValue.Create(value), null, "http://apm.test/x");

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record World(ModelFactory Factory, Clock Clock, Script Script, PropertyRefreshRunner Runner, string[] Ids);

    private async Task<World> BuildAsync(int services, string every = "1m", string window = "", Dictionary<string, string?>? settings = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"refresh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "svc.csv"),
            "id,name,monitored,is_running\n" + string.Join("\n", Enumerable.Range(1, services).Select(i => $"s{i},Service {i},true,")) + "\nx1,Unmonitored,false,\n");
        File.WriteAllText(Path.Combine(folder, "model.json"), $$"""
            { "name": "T",
              "types": [ { "name": "Svc", "source": { "file": "svc.csv", "key": "id", "name": "name" },
                "fields": [ { "key": "monitored", "type": "boolean" },
                  { "key": "is_running", "type": "boolean", "refresh": {
                    "source": "apm", "request": "health", "with": { "id": "{key}" }, "every": "{{every}}", {{window}}
                    "select": { "field": "monitored", "equals": "true" } } } ] } ] }
            """);
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(Path.Combine(folder, "model.json"), TextWriter.Null);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:BaseUrl"] = "https://apm.test",
            ["Refresh:Sources:apm:PerSecond"] = "1000",
        }).AddInMemoryCollection(settings ?? []).Build();
        var clock = new Clock(Start);
        var script = new Script();
        var runner = new PropertyRefreshRunner(() => ["m"], _ => factory.CreateDbContext(), new RefreshSources(config), [script], clock, NullLogger.Instance);
        await using var db = factory.CreateDbContext();
        var ids = await db.Nodes.Where(n => n.Type == "Svc" && n.Key != "x1").Select(n => n.Id).ToArrayAsync();
        return new World(factory, clock, script, runner, ids);
    }

    private static async Task<string?> RunningAsync(World world, string key)
    {
        await using var db = world.Factory.CreateDbContext();
        var props = await db.Nodes.Where(n => n.Key == key).Select(n => n.Props).SingleAsync();
        return JsonNode.Parse(props)?["is_running"]?.ToString();
    }

    [Fact]
    public async Task Only_the_selected_records_get_a_row_and_nothing_is_asked_before_its_slot()
    {
        var world = await BuildAsync(5);
        Assert.Equal(0, await world.Runner.RunOnceAsync(default));
        await using var db = world.Factory.CreateDbContext();
        Assert.Equal(5, await db.RefreshStates.CountAsync());
        Assert.All(await db.RefreshStates.ToListAsync(), s => Assert.True(s.NextDueAt > Start && s.NextDueAt <= Start.AddMinutes(1)));
    }

    [Fact]
    public async Task A_due_record_is_asked_and_its_value_written_with_history()
    {
        var world = await BuildAsync(3);
        await world.Runner.RunOnceAsync(default);
        foreach (var key in new[] { "s1", "s2", "s3" })
        {
            world.Script.Answers[key] = Up(key != "s2");
        }

        world.Clock.Now = Start.AddMinutes(2);
        Assert.Equal(3, await world.Runner.RunOnceAsync(default));
        Assert.Equal("true", await RunningAsync(world, "s1"));
        Assert.Equal("false", await RunningAsync(world, "s2"));
        await using var db = world.Factory.CreateDbContext();
        // One change set for the whole batch of three.
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == JustificationKind.Refresh));
        Assert.Equal(3, await db.Changes.CountAsync(c => c.FieldKey == "is_running"));
        Assert.All(await db.RefreshStates.ToListAsync(), s => Assert.Equal(RefreshStatus.Ok, s.Status));
    }

    [Fact]
    public async Task An_unchanged_answer_writes_no_history()
    {
        var world = await BuildAsync(2);
        await world.Runner.RunOnceAsync(default);
        world.Script.Answers["s1"] = Up(true);
        world.Script.Answers["s2"] = Up(true);
        world.Clock.Now = Start.AddMinutes(2);
        await world.Runner.RunOnceAsync(default);
        world.Clock.Now = Start.AddMinutes(4);
        await world.Runner.RunOnceAsync(default);
        await using var db = world.Factory.CreateDbContext();
        // Only the first pass changed anything, so the second wrote no change set.
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == JustificationKind.Refresh));
        Assert.Equal(2, await db.Changes.CountAsync(c => c.FieldKey == "is_running"));
        Assert.All(await db.RefreshStates.ToListAsync(), s => Assert.True(s.LastCheckedAt > Start.AddMinutes(3)));
    }

    [Fact]
    public async Task A_failure_keeps_the_old_value_and_is_recorded()
    {
        var world = await BuildAsync(1);
        await world.Runner.RunOnceAsync(default);
        world.Script.Answers["s1"] = Up(true);
        world.Clock.Now = Start.AddMinutes(2);
        await world.Runner.RunOnceAsync(default);
        world.Script.Answers.Clear();
        world.Clock.Now = Start.AddMinutes(4);
        await world.Runner.RunOnceAsync(default);
        Assert.Equal("true", await RunningAsync(world, "s1"));
        await using var db = world.Factory.CreateDbContext();
        var state = await db.RefreshStates.SingleAsync();
        Assert.Equal(RefreshStatus.Failed, state.Status);
        Assert.Equal(1, state.Failures);
        Assert.Contains("404", state.Detail);
    }

    [Fact]
    public async Task A_transient_failure_backs_off_further_each_time()
    {
        var world = await BuildAsync(1);
        await world.Runner.RunOnceAsync(default);
        world.Script.Answers["s1"] = new RefreshAnswer(RefreshAnswerKind.Transient, null, "the source answered 503", "http://apm.test/x");
        var previous = Start;
        var waits = new List<TimeSpan>();
        for (var i = 0; i < 3; i++)
        {
            world.Clock.Now = (await DueAsync(world)) + TimeSpan.FromSeconds(1);
            await world.Runner.RunOnceAsync(default);
            var due = await DueAsync(world);
            waits.Add(due - world.Clock.Now);
            previous = due;
        }

        Assert.True(waits[1] > waits[0] && waits[2] > waits[1], string.Join(", ", waits));
    }

    private static async Task<DateTimeOffset> DueAsync(World world)
    {
        await using var db = world.Factory.CreateDbContext();
        return await db.RefreshStates.Select(s => s.NextDueAt).SingleAsync();
    }

    [Fact]
    public async Task Twenty_permanent_failures_in_a_row_block_the_field_until_its_definition_changes()
    {
        var world = await BuildAsync(25);
        await world.Runner.RunOnceAsync(default);
        world.Clock.Now = Start.AddMinutes(2);
        await world.Runner.RunOnceAsync(default);
        await using var db = world.Factory.CreateDbContext();
        Assert.All(await db.RefreshStates.ToListAsync(), s => Assert.Equal(RefreshStatus.Blocked, s.Status));
        var asked = world.Script.Asked.Count;
        world.Clock.Now = Start.AddDays(1);
        await world.Runner.RunOnceAsync(default);
        Assert.Equal(asked, world.Script.Asked.Count);
    }

    [Fact]
    public async Task Two_runners_never_ask_about_the_same_record_at_once()
    {
        var world = await BuildAsync(40);
        await world.Runner.RunOnceAsync(default);
        foreach (var key in Enumerable.Range(1, 40))
        {
            world.Script.Answers[$"s{key}"] = Up(true);
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:BaseUrl"] = "https://apm.test",
            ["Refresh:Sources:apm:PerSecond"] = "1000",
        }).Build();
        var other = new PropertyRefreshRunner(() => ["m"], _ => world.Factory.CreateDbContext(), new RefreshSources(config), [world.Script], world.Clock, NullLogger.Instance);
        world.Clock.Now = Start.AddMinutes(2);
        await Task.WhenAll(world.Runner.RunOnceAsync(default), other.RunOnceAsync(default));
        Assert.Equal(40, world.Script.Asked.Count);
        Assert.Equal(40, world.Script.Asked.Distinct().Count());
    }

    [Fact]
    public async Task A_request_for_one_record_asks_only_that_record_and_ignores_the_window()
    {
        // A window that is shut at the test's time (12:00 UTC), so only a person's own request can ask.
        var world = await BuildAsync(3, "1d", "\"window\": { \"from\": \"22:00\", \"to\": \"06:00\" },");
        await world.Runner.RunOnceAsync(default);
        foreach (var key in new[] { "s1", "s2", "s3" })
        {
            world.Script.Answers[key] = Up(true);
        }

        Assert.Equal(0, await world.Runner.RunOnceAsync(default));
        await using var db = world.Factory.CreateDbContext();
        var only = await db.Nodes.Where(n => n.Key == "s2").Select(n => n.Id).SingleAsync();
        Assert.Equal(1, await world.Runner.RunModelAsync("m", "is_running", true, 1, default, only));
        Assert.Equal(["s2"], world.Script.Asked);
        Assert.Equal("true", await RunningAsync(world, "s2"));
        Assert.Null(await RunningAsync(world, "s1"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task No_more_calls_wait_for_an_answer_at_once_than_the_source_allows(int concurrency)
    {
        var world = await BuildAsync(12, settings: new() { ["Refresh:Sources:apm:Concurrency"] = concurrency.ToString() });
        world.Script.Hold = () => Task.Delay(50);
        foreach (var key in Enumerable.Range(1, 12))
        {
            world.Script.Answers[$"s{key}"] = Up(true);
        }

        Assert.Equal(12, await world.Runner.RunModelAsync("m", "is_running", true, int.MaxValue, default));
        Assert.Equal(concurrency, world.Script.MostAtOnce);
        await using var db = world.Factory.CreateDbContext();
        Assert.All(await db.RefreshStates.ToListAsync(), s => Assert.Equal(RefreshStatus.Ok, s.Status));
    }

    [Fact]
    public async Task A_persons_request_asks_every_record_though_a_scheduled_pass_is_held_to_the_rate()
    {
        // A replay isn't paced, so a rate of one call every two seconds (15 a pass) doesn't make the test wait.
        var world = await BuildAsync(40, settings: new()
        {
            ["Refresh:Sources:apm:Mode"] = "replay",
            ["Refresh:Sources:apm:Replay:File"] = "unused.csv",
            ["Refresh:Sources:apm:PerSecond"] = "0.5",
        });
        foreach (var key in Enumerable.Range(1, 40))
        {
            world.Script.Answers[$"s{key}"] = Up(true);
        }

        await world.Runner.RunOnceAsync(default);
        world.Clock.Now = Start.AddMinutes(2);
        Assert.Equal(15, await world.Runner.RunOnceAsync(default));
        world.Clock.Now = Start.AddMinutes(3);
        Assert.Equal(40, await world.Runner.RunModelAsync("m", "is_running", true, int.MaxValue, default));
    }

    [Fact]
    public async Task A_scheduled_pass_leaves_a_field_that_a_persons_request_is_asking_about()
    {
        var world = await BuildAsync(3);
        await world.Runner.RunOnceAsync(default);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        world.Script.Hold = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        foreach (var key in new[] { "s1", "s2", "s3" })
        {
            world.Script.Answers[key] = Up(true);
        }

        world.Clock.Now = Start.AddMinutes(2);
        var request = world.Runner.RunModelAsync("m", "is_running", true, int.MaxValue, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // Long past the claim's lease, which is when another run could otherwise take the same records.
        world.Clock.Now = Start.AddHours(1);
        Assert.Equal(0, await world.Runner.RunOnceAsync(default));
        release.SetResult();
        Assert.Equal(3, await request);
        Assert.Equal(3, world.Script.Asked.Count);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    public void A_concurrency_outside_the_limits_is_a_problem(string concurrency)
    {
        var sources = new RefreshSources(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:BaseUrl"] = "https://apm.test",
            ["Refresh:Sources:apm:Concurrency"] = concurrency,
        }).Build());

        Assert.Contains("Use 1 to 100", Assert.Single(sources.Problems(sources.Find("apm")!)));
    }

    [Fact]
    public async Task A_record_that_no_longer_qualifies_loses_its_row_and_a_deleted_one_is_cleaned_up()
    {
        var world = await BuildAsync(3);
        await world.Runner.RunOnceAsync(default);
        await using (var db = world.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlAsync($"UPDATE node SET props = jsonb_set(props, '{{monitored}}', '\"false\"') WHERE key = 's1'");
            await db.Database.ExecuteSqlAsync($"DELETE FROM node WHERE key = 's2'");
        }

        world.Clock.Now = Start.AddMinutes(10);
        await world.Runner.RunOnceAsync(default);
        await using var after = world.Factory.CreateDbContext();
        Assert.Equal(1, await after.RefreshStates.CountAsync());
    }
}
