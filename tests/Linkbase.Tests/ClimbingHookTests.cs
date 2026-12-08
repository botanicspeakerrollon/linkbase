using System.Globalization;
using System.Text.Json.Nodes;
using Linkbase.Core;
using Linkbase.Core.Records;
using Linkbase.Data;
using Linkbase.Domains.Climbing.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Linkbase.Domains.Climbing;

namespace Linkbase.Tests;

// The climbing module's behaviour on the generic store: grade ranks, ascents named for their routes, and trips. Everything
// here is made up. See docs/history/climbing-to-generic-plan.md.
[Trait("Category", "Database")]
public sealed class ClimbingHookTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private static readonly string ModelPath = RepoPaths.Resolve("models/climbing/model.json");
    private readonly string _corrections = Path.Combine(Path.GetTempPath(), $"corrections-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_corrections))
        {
            File.Delete(_corrections);
        }
    }

    private RecordRepository Records(ModelFactory factory)
    {
        File.WriteAllText(_corrections, """{ "partnerRenames": [], "mountainProjectPartners": [], "tripMerges": [] }""");
        var hook = new ClimbingRecordHook(factory, new GenericTripService(factory), () => _corrections, NullLogger<ClimbingRecordHook>.Instance);
        return new RecordRepository(factory, new RecordHooks([hook]), Linkbase.Core.Security.FieldPolicy.Unrestricted);
    }

    private static async Task<string> IdOfAsync(ModelFactory factory, string type, string name)
    {
        await using var db = factory.CreateDbContext();
        return await db.Nodes.Where(n => n.Type == type && n.Name == name).Select(n => n.Id).SingleAsync();
    }

    private static string Rank(GradeSystem system, string grade) =>
        GradeRanking.Rank(system, grade)!.Value.ToString(CultureInfo.InvariantCulture);

    private static RecordInput Ascent(string routeId, string date) =>
        new("Ascent", new Dictionary<string, string?> { ["date"] = date, ["date_precision"] = "day", ["style"] = "lead", ["source"] = "manual" })
        {
            Links = [new NewLink("OF", routeId)],
        };

    [Fact]
    public async Task Rebuilding_trips_keeps_the_labels_their_records_and_links_were_given()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        await using (var before = target.CreateDbContext())
        {
            await before.Nodes.Where(n => n.Type == "Trip").ExecuteUpdateAsync(s => s.SetProperty(n => n.LabelLevel, (short)2));
            await before.NodeLinks.Where(l => l.RelType == "ON_TRIP").ExecuteUpdateAsync(s => s.SetProperty(l => l.LabelAll, new[] { "Private" }));
        }

        await new GenericTripService(target).RebuildAsync([]);

        await using var db = target.CreateDbContext();
        Assert.All(await db.Nodes.AsNoTracking().Where(n => n.Type == "Trip").ToListAsync(), n => Assert.Equal(2, n.LabelLevel));
        Assert.All(await db.NodeLinks.AsNoTracking().Where(l => l.RelType == "ON_TRIP").ToListAsync(), l => Assert.Equal(["Private"], l.LabelAll));
    }

    [Fact]
    public async Task Rebuilding_trips_keeps_their_keys_and_links()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        await using var before = target.CreateDbContext();
        var keys = await before.Nodes.AsNoTracking().Where(n => n.Type == "Trip").OrderBy(n => n.Key).Select(n => n.Id).ToListAsync();

        await new GenericTripService(target).RebuildAsync([]);

        await using var db = target.CreateDbContext();
        Assert.Equal(keys, await db.Nodes.AsNoTracking().Where(n => n.Type == "Trip").OrderBy(n => n.Key).Select(n => n.Id).ToListAsync());
        Assert.Equal(3, await db.NodeLinks.CountAsync(l => l.RelType == "ON_TRIP"));
        Assert.Equal(2, await db.NodeLinks.CountAsync(l => l.RelType == "VISITED"));
    }

    [Fact]
    public async Task Rebuilding_trips_copes_with_an_area_filed_under_two_parents()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        var downs = await IdOfAsync(target, "Area", "The Downs");
        var gaule = await IdOfAsync(target, "Area", "Gaule");
        await using (var db = target.CreateDbContext())
        {
            db.NodeLinks.Add(new NodeLink { SourceId = downs, RelType = "IN", TargetId = gaule });
            await db.SaveChangesAsync();
        }

        var summary = await new GenericTripService(target).RebuildAsync([]);

        Assert.True(summary.Trips > 0);
    }

    [Fact]
    public async Task A_route_gets_its_grade_rank_when_saved()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        var records = Records(target);
        var crag = await IdOfAsync(target, "Crag", "Hollow Tor");

        var key = await records.CreateAsync("Route", null, new RecordInput("Hard Corner", new Dictionary<string, string?>
        {
            ["grade"] = "E2 5c",
            ["grade_system"] = "uk_trad",
        })
        { Links = [new NewLink("AT", crag)] });

        Assert.Equal(Rank(GradeSystem.UkTrad, "E2 5c"), (await records.GetAsync("Route", key))!.Values["grade_rank"]);

        await records.UpdateAsync("route:" + key, new RecordInput("Hard Corner", new Dictionary<string, string?> { ["grade"] = "6a", ["grade_system"] = "french" }));
        Assert.Equal(Rank(GradeSystem.French, "6a"), (await records.GetAsync("Route", key))!.Values["grade_rank"]);
    }

    [Fact]
    public async Task A_new_ascent_is_named_for_its_route_and_joins_the_trips()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        var records = Records(target);
        var route = await IdOfAsync(target, "Route", "Slab Happy");

        var key = await records.CreateAsync("Ascent", null, Ascent(route, "2023-03-04"));

        Assert.Equal("Slab Happy", (await records.GetAsync("Ascent", key))!.Name);
        await using var db = target.CreateDbContext();
        var trip = await db.NodeLinks.Where(l => l.SourceId == "ascent:" + key && l.RelType == "ON_TRIP").Select(l => l.TargetId).SingleAsync();
        Assert.StartsWith("trip:", trip);
        Assert.True(await db.NodeLinks.AnyAsync(l => l.SourceId == trip && l.RelType == "VISITED"));
    }

    [Fact]
    public async Task Renaming_a_route_renames_its_ascents_and_moving_an_ascent_moves_its_trip()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        var records = Records(target);
        var route = await IdOfAsync(target, "Route", "La Bleue");
        var key = await records.CreateAsync("Ascent", null, Ascent(route, "2023-08-01"));
        string before;
        await using (var db = target.CreateDbContext())
        {
            before = await db.NodeLinks.Where(l => l.SourceId == "ascent:" + key && l.RelType == "ON_TRIP").Select(l => l.TargetId).SingleAsync();
        }

        await records.UpdateAsync(route, new RecordInput("La Bleue Renamed", new Dictionary<string, string?> { ["grade"] = "6a+", ["grade_system"] = "french" }));

        // The rename isn't in the history, but other systems hear of it as a derived change.
        await using (var db = target.CreateDbContext())
        {
            var derived = await db.ChangeEvents.AsNoTracking().Where(e => e.Kind == JustificationKind.Derived).Select(e => e.Entities).ToListAsync();
            Assert.Contains(derived, e => System.Text.Json.Nodes.JsonNode.Parse(e)!.AsArray().Any(n =>
                (string?)n!["id"] == $"ascent:{key}"
                && n["fields"]!.AsArray().Select(f => (string?)f).SequenceEqual(["name"])));
        }

        await records.UpdateAsync("ascent:" + key, new RecordInput("Ascent", new Dictionary<string, string?>
        {
            ["date"] = "2019-01-05",
            ["date_precision"] = "day",
            ["style"] = "lead",
            ["source"] = "manual",
        }));

        string now;
        await using (var db = target.CreateDbContext())
        {
            Assert.Equal("La Bleue Renamed", (await db.Nodes.SingleAsync(n => n.Id == "ascent:" + key)).Name);
            now = await db.NodeLinks.Where(l => l.SourceId == "ascent:" + key && l.RelType == "ON_TRIP").Select(l => l.TargetId).SingleAsync();
            Assert.NotEqual(before, now);
        }

        // Deleting the only ascent of a trip takes the trip with it.
        await records.DeleteAsync("ascent:" + key);
        await using var last = target.CreateDbContext();
        Assert.False(await last.NodeLinks.AnyAsync(l => l.TargetId == now));
        Assert.False(await last.Nodes.AnyAsync(n => n.Id == now));
    }

    [Fact]
    public async Task Without_the_corrections_file_trips_are_left_alone()
    {
        var target = await MadeUpLogbook.CreateAsync(fixture);
        var records = Records(target);
        File.Delete(_corrections);
        var route = await IdOfAsync(target, "Route", "Slab Happy");
        int trips;
        await using (var db = target.CreateDbContext())
        {
            trips = await db.Nodes.CountAsync(n => n.Type == "Trip");
        }

        await records.CreateAsync("Ascent", null, Ascent(route, "2023-03-04"));

        await using var after = target.CreateDbContext();
        Assert.Equal(trips, await after.Nodes.CountAsync(n => n.Type == "Trip"));
    }
}
