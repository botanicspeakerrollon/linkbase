using Linkbase.Core.Models;
using Linkbase.Core.Refresh;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Linkbase.Tests;

// The `refresh` commands and the one runner behind Refresh now (INT-7), against a real database with a scripted source.
[Trait("Category", "Database")]
public sealed class RefreshCommandsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Script : IRefreshSourceKind
    {
        public string Id => HttpJsonSourceKind.KindId;
        public Func<Task> Hold { get; set; } = () => Task.CompletedTask;
        public Exception? Throws { get; set; }
        public int Asked { get; private set; }
        public IEnumerable<string> Problems(RefreshSource source, ModelRefresh refresh) => [];

        public async Task<RefreshAnswer> FetchAsync(RefreshRequest request, CancellationToken cancellationToken)
        {
            Asked++;
            await Hold().WaitAsync(cancellationToken);
            return Throws is not null
                ? throw Throws
                : new RefreshAnswer(RefreshAnswerKind.Value, System.Text.Json.Nodes.JsonValue.Create(true), null, "http://apm.test/x");
        }
    }

    private sealed record World(RefreshCommands Commands, RefreshCoordinator Coordinator, Script Script, StringWriter Output);

    private async Task<World> BuildAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"refresh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "svc.csv"), "id,name,monitored,is_running\ns1,Service 1,true,\ns2,Service 2,true,\nx1,Unmonitored,false,\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "model.json"), """
            { "name": "T",
              "types": [ { "name": "Svc", "source": { "file": "svc.csv", "key": "id", "name": "name" },
                "fields": [ { "key": "monitored", "type": "boolean" },
                  { "key": "is_running", "type": "boolean", "refresh": {
                    "source": "apm", "request": "health", "with": { "id": "{key}" }, "every": "1h",
                    "select": { "field": "monitored", "equals": "true" } } } ] } ] }
            """);
        var connectionString = await fixture.CreateModelDatabaseAsync("SELECT 1");
        await new ModelLoader(new ModelFactory(connectionString), Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(Path.Combine(folder, "model.json"), TextWriter.Null);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Models:m:Name"] = "Monitored",
            ["ConnectionStrings:m"] = connectionString,
            ["Refresh:Sources:apm:BaseUrl"] = "https://apm.test",
            ["Refresh:Sources:apm:PerSecond"] = "1000",
        }).Build();
        var script = new Script();
        var catalog = new ModelCatalog(configuration, Linkbase.Domains.RegisteredDomains.Registry);
        var sources = new RefreshSources(configuration);
        var coordinator = new RefreshCoordinator(catalog, sources, [script], TimeProvider.System, NullLogger<RefreshCoordinator>.Instance);
        var services = new ServiceCollection()
            .AddSingleton(catalog)
            .AddSingleton(coordinator)
            .AddSingleton(TimeProvider.System)
            .AddSingleton(new RefreshRepository(new ModelFactory(connectionString), new CurrentModel(catalog, Linkbase.Domains.RegisteredDomains.Registry), coordinator, sources, TimeProvider.System, FieldPolicy.Unrestricted))
            .BuildServiceProvider();
        var output = new StringWriter();
        return new World(new RefreshCommands(services, output), coordinator, script, output);
    }

    [Theory]
    [InlineData(true, "refresh", "status")]
    [InlineData(true, "refresh", "status", "m")]
    [InlineData(true, "refresh", "run", "m", "is_running")]
    [InlineData(true, "refresh", "test", "m", "is_running", "s1")]
    [InlineData(false, "refresh")]
    [InlineData(false, "refresh", "run", "m")]
    [InlineData(false, "model", "list")]
    public void Only_the_refresh_commands_are_recognised(bool expected, params string[] args) => Assert.Equal(expected, RefreshCommands.IsCommand(args));

    [Theory]
    [InlineData("refresh", "status")]
    [InlineData("refresh", "status", "m")]
    public async Task Status_lists_each_refreshed_field_with_its_counts(params string[] args)
    {
        var world = await BuildAsync();

        Assert.Equal(0, await world.Commands.RunAsync(args));

        var text = world.Output.ToString();
        Assert.Contains("Monitored:", text);
        Assert.Contains("Svc.is_running every 1h from apm:", text);
        Assert.Contains("0 ok", text);
    }

    [Fact]
    public async Task Run_asks_every_selected_record_and_status_then_counts_them()
    {
        var world = await BuildAsync();

        Assert.Equal(0, await world.Commands.RunAsync(["refresh", "run", "m", "is_running"]));
        Assert.Contains("Asked 2 records for is_running on Monitored.", world.Output.ToString());
        Assert.Equal(2, world.Script.Asked);

        Assert.Equal(0, await world.Commands.RunAsync(["refresh", "status", "m"]));
        Assert.Contains("2 ok", world.Output.ToString());
    }

    [Fact]
    public async Task Test_asks_one_record_and_shows_how_it_went()
    {
        var world = await BuildAsync();

        Assert.Equal(0, await world.Commands.RunAsync(["refresh", "test", "m", "is_running", "s1"]));

        var text = world.Output.ToString();
        Assert.Contains("Asked 1 record for is_running", text);
        Assert.Contains("next due", text);
        Assert.Equal(1, world.Script.Asked);
    }

    [Fact]
    public async Task Test_says_when_the_record_isnt_one_the_field_refreshes()
    {
        var world = await BuildAsync();

        Assert.Equal(0, await world.Commands.RunAsync(["refresh", "test", "m", "is_running", "x1"]));

        Assert.Contains("isn't one the field refreshes", world.Output.ToString());
        Assert.Equal(0, world.Script.Asked);
    }

    [Theory]
    [InlineData("There's no model 'nope'", "refresh", "status", "nope")]
    [InlineData("There's no model 'nope'", "refresh", "run", "nope", "is_running")]
    [InlineData("has no record with key 'zz'", "refresh", "test", "m", "is_running", "zz")]
    public async Task A_model_or_record_that_isnt_there_fails_with_the_reason(string says, params string[] args)
    {
        var world = await BuildAsync();

        Assert.Equal(1, await world.Commands.RunAsync(args));

        Assert.Contains(says, world.Output.ToString());
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the refresh.");
            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task Refresh_now_runs_one_at_a_time_for_a_field_and_can_be_started_again_after()
    {
        var world = await BuildAsync();
        var gate = new TaskCompletionSource();
        world.Script.Hold = () => gate.Task;

        Assert.True(world.Coordinator.Start("m", "is_running"));
        Assert.False(world.Coordinator.Start("m", "is_running"));
        Assert.True(world.Coordinator.IsRunning("m", "is_running"));
        Assert.False(world.Coordinator.IsRunning("m", "other"));

        gate.SetResult();
        await UntilAsync(() => !world.Coordinator.IsRunning("m", "is_running"));
        Assert.True(world.Coordinator.Start("m", "is_running"));
        await UntilAsync(() => !world.Coordinator.IsRunning("m", "is_running"));
    }

    [Fact]
    public async Task A_refresh_that_fails_or_is_stopped_leaves_the_field_free()
    {
        var world = await BuildAsync();
        Assert.True(world.Coordinator.Start("no-such-model", "is_running"));
        await UntilAsync(() => !world.Coordinator.IsRunning("no-such-model", "is_running"));

        world.Script.Hold = () => new TaskCompletionSource().Task;
        Assert.True(world.Coordinator.Start("m", "is_running"));
        await UntilAsync(() => world.Script.Asked > 0);
        world.Coordinator.Dispose();
        await UntilAsync(() => !world.Coordinator.IsRunning("m", "is_running"));
    }
}
