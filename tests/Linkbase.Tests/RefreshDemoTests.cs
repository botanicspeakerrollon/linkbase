using Linkbase.Core;
using System.Text.Json.Nodes;
using Linkbase.Core.Models;
using Linkbase.Core.Refresh;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Linkbase.Tests;

// The demo's wiring (INT-7): the real ArchiMate model, its real replay file and the real http-json kind, on a clock the test moves.
[Trait("Category", "Database")]
public sealed class RefreshDemoTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task The_archimate_demo_starts_with_sixty_components_up_and_then_follows_the_script()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(RepoPaths.Resolve("models/archimate/model.json"), TextWriter.Null);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:Mode"] = "replay",
            ["Refresh:Sources:apm:PerSecond"] = "1000",
            ["Refresh:Sources:apm:Replay:File"] = "models/archimate/apm/replay.csv",
            ["Refresh:Sources:apm:Requests:health:Path"] = "/v1/services/{id}/health",
            ["Refresh:Sources:apm:Requests:health:Value"] = "$.status",
            ["Refresh:Sources:apm:Requests:health:Map:up"] = "true",
            ["Refresh:Sources:apm:Requests:health:Map:down"] = "false",
        }).Build();
        var clock = new Clock(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
        var replay = new ReplayTransport(clock, file => RepoPaths.Resolve(file));
        var kind = new HttpJsonSourceKind(null!, replay);
        var runner = new PropertyRefreshRunner(() => ["m"], _ => factory.CreateDbContext(), new RefreshSources(config), [kind], clock, NullLogger.Instance);

        // Only the monitored components are asked (the runner makes their rows on its first pass).
        var firstPass = await runner.RunModelAsync("m", "is_running", true, 1000, default);
        await using (var probe = factory.CreateDbContext())
        {
            var summary = string.Join(", ", (await probe.RefreshStates.GroupBy(s => s.Status + "/" + s.Detail).Select(g => g.Key + "=" + g.Count()).ToListAsync()));
            Assert.True(firstPass == 60, $"asked {firstPass}: {summary}");
        }

        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(60, await db.RefreshStates.CountAsync(s => s.Status == RefreshStatus.Ok));
            var props = await db.Nodes.Where(n => n.Type == "ApplicationComponent").Select(n => n.Props).ToListAsync();
            var running = props.Select(p => JsonNode.Parse(p)?["is_running"]?.ToString()).Where(v => v is not null).ToList();
            Assert.Equal(60, running.Count);
            Assert.All(running, v => Assert.Equal("true", v, ignoreCase: true));
        }

        // Two hours into the script some are down, and each flip is in history with where it came from.
        clock.Now = clock.Now.AddHours(2);
        await runner.RunModelAsync("m", "is_running", true, 1000, default);
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(60, await db.RefreshStates.CountAsync(s => s.Status == RefreshStatus.Ok));
            var props = await db.Nodes.Where(n => n.Type == "ApplicationComponent").Select(n => n.Props).ToListAsync();
            Assert.Contains(props, p => string.Equals(JsonNode.Parse(p)?["is_running"]?.ToString(), "false", StringComparison.OrdinalIgnoreCase));
            Assert.True(await db.RefreshStates.AnyAsync(s => s.LastChangedAt != null));
        }
    }

    [Fact]
    public async Task The_scanner_demo_reads_a_severity_for_every_monitored_component()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await new ModelLoader(factory, Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(RepoPaths.Resolve("models/archimate/model.json"), TextWriter.Null);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:scanner:Kind"] = Linkbase.Core.Refresh.Examples.VulnerabilityScannerSourceKind.KindId,
            ["Refresh:Sources:scanner:Mode"] = "replay",
            ["Refresh:Sources:scanner:PerSecond"] = "1000",
            ["Refresh:Sources:scanner:Replay:File"] = "models/archimate/scanner/replay.csv",
            ["Refresh:Sources:scanner:Settings:ClientId"] = "linkbase-demo",
        }).Build();
        var clock = new Clock(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
        var sources = new RefreshSources(config);
        var kind = new Linkbase.Core.Refresh.Examples.VulnerabilityScannerSourceKind(sources, null!, new ReplayTransport(clock, file => RepoPaths.Resolve(file)), clock);
        var runner = new PropertyRefreshRunner(() => ["m"], _ => factory.CreateDbContext(), sources, [kind], clock, NullLogger.Instance);

        Assert.Equal(60, await runner.RunModelAsync("m", "worst_open_finding", true, 1000, default));

        await using var db = factory.CreateDbContext();
        var failed = await db.RefreshStates.Where(s => s.Status != RefreshStatus.Ok).Select(s => s.NodeId + " " + s.Detail).ToListAsync();
        Assert.True(failed.Count == 0, string.Join("; ", failed.Take(5)));
    }
}
