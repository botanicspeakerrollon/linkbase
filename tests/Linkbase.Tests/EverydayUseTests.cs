using Bunit;
using Linkbase.Core;
using Linkbase.Core.Explore;
using Linkbase.Components.Pages;
using Linkbase.Core.Cleanup;
using Linkbase.Core.Graph;
using Linkbase.Core.History;
using Linkbase.Core.Home;
using Linkbase.Core.Paths;
using Linkbase.Core.Records;
using Linkbase.Core.Timeline;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// The home page's panels, cleanup, paths between records, the history near a record, and the timeline and "as of" view. All run on
// the made-up consultancy, with every change recorded and no reason needed.
[Trait("Category", "Database")]
public sealed class EverydayUseTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly string Example = RepoPaths.Resolve("models/consultancy/model.json");

    private sealed record World(ModelFactory Factory, RecordRepository Records, GraphRepository Graph)
    {
        public CleanupRepository Cleanup => new(Factory, Linkbase.Core.Security.FieldPolicy.Unrestricted);
        public HistoryRepository History => new(Factory, Linkbase.Core.Security.FieldPolicy.Unrestricted);
        public PathRepository Paths => new(Factory);
        public TraceRepository Trace => new(Factory);
        public TimelineRepository Timeline => new(Factory, Linkbase.Core.Security.FieldPolicy.Unrestricted, Utc);
        public HomeRepository Home => new(Factory, Utc, Linkbase.Core.Security.FieldPolicy.Unrestricted);
        private static TimeProvider Utc => new Linkbase.Core.Time.AppTimeProvider(TimeZoneInfo.Utc);
    }

    private async Task<World> ExampleAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, Example, TextWriter.Null);
        return new World(factory, new RecordRepository(factory, Linkbase.Core.Records.RecordHooks.None, Linkbase.Core.Security.FieldPolicy.Unrestricted), new GraphRepository(factory, Linkbase.Domains.RegisteredDomains.Registry, Linkbase.Core.Security.FieldPolicy.Unrestricted));
    }

    private static async Task<string> PersonAsync(World world, string name, Dictionary<string, string?>? values = null, IEnumerable<NewLink>? links = null) =>
        $"person:{await world.Records.CreateAsync("Person", null, TestModels.Person(name, values, links))}";

    private static async Task<string> ProjectAsync(World world, string name) =>
        $"project:{await world.Records.CreateAsync("Project", null, new RecordInput(name, new Dictionary<string, string?> { ["status"] = "active" }))}";

    // The latest time anything was saved, whether the audit trail or a record's own stamp, which are made by two clocks.
    private static async Task<DateTimeOffset> LatestAsync(World world)
    {
        await using var db = world.Factory.CreateDbContext();
        var changed = await db.ChangeSets.MaxAsync(s => s.CreatedAt);
        var created = await db.Nodes.MaxAsync(n => n.CreatedAt);
        return changed > created ? changed : created;
    }

    [Fact]
    public async Task Home_lists_recent_records_changes_and_growth_and_leaves_out_what_was_not_logged()
    {
        var world = await ExampleAsync();
        var name = $"Recent {Guid.NewGuid():N}";
        var id = await PersonAsync(world, name);

        var records = await world.Home.RecentRecordsAsync(5);
        var recent = records.First();
        Assert.Equal(id, recent.Id);
        Assert.True(recent.Added);
        Assert.Equal(name, recent.Name);

        await world.Records.UpdateAsync(id, TestModels.Person(name, new() { ["title"] = "Designer" }));
        var edited = (await world.Home.RecentRecordsAsync(5)).Where(r => r.Id == id).ToList();
        Assert.Single(edited);

        var changes = await world.Home.RecentChangesAsync(3);
        Assert.Equal(JustificationKind.Manual, changes[0].Kind);
        Assert.True(changes[0].Changes > 0);

        var growth = await world.Home.GrowthAsync(3, DateTimeOffset.UtcNow);
        Assert.Equal(3, growth.Count);
        Assert.True(growth[^1].Count >= 1);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).Month, growth[^1].Month.Month);
    }

    [Fact]
    public async Task Cleanup_finds_names_that_match_ignoring_case_and_spacing()
    {
        var world = await ExampleAsync();
        var stem = $"Dup{Guid.NewGuid():N}";
        await PersonAsync(world, $"{stem} Adams");
        await PersonAsync(world, $"  {stem.ToLowerInvariant()}   adams ");
        await PersonAsync(world, $"{stem} Brown");

        var found = await world.Cleanup.DuplicatesAsync("Person");

        var group = Assert.Single(found.Groups, g => g.Name.Contains(stem, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, group.Records.Count);
        Assert.DoesNotContain(found.Groups, g => g.Name.Contains("Brown", StringComparison.OrdinalIgnoreCase) && g.Name.Contains(stem, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Cleanup_finds_records_with_no_links_and_records_missing_a_required_value()
    {
        var world = await ExampleAsync();
        var lonely = await PersonAsync(world, $"Lonely {Guid.NewGuid():N}");
        await using (var db = world.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("INSERT INTO node (id, type, key, name, props) VALUES ('project:no-status', 'Project', 'no-status', 'No status', '{{}}')");
        }

        var unlinked = await world.Cleanup.UnlinkedAsync("Person");
        Assert.Contains(unlinked.Items, r => r.Id == lonely);

        var missing = await world.Cleanup.MissingRequiredAsync("Project");
        var issue = Assert.Single(missing.Items);
        Assert.Equal("project:no-status", issue.Id);
        Assert.Equal("No status", issue.Problem);
    }

    [Fact]
    public async Task Cleanup_finds_records_missing_a_link_their_type_requires()
    {
        var world = await ExampleAsync();
        var lonely = await PersonAsync(world, $"Unassigned {Guid.NewGuid():N}");
        var project = await ProjectAsync(world, $"Busy {Guid.NewGuid():N}");
        var busy = await PersonAsync(world, $"Assigned {Guid.NewGuid():N}", links: [new NewLink("WORKS_ON", project)]);
        await using (var db = world.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE link_definition SET required = true WHERE source_type = 'Person' AND rel_type = 'WORKS_ON'");
        }

        var missing = await world.Cleanup.MissingRequiredAsync("Person");

        var issue = Assert.Single(missing.Items, r => r.Id == lonely);
        Assert.Equal("No Person WORKS_ON Project link", issue.Problem);
        Assert.DoesNotContain(missing.Items, r => r.Id == busy);
    }

    [Fact]
    public async Task Merging_moves_links_fills_gaps_keeps_the_kept_records_values_and_is_recorded()
    {
        var world = await ExampleAsync();
        var project = await ProjectAsync(world, "Merge project");
        var other = await ProjectAsync(world, "Other project");
        var keep = await PersonAsync(world, "Merge Person", new() { ["skills"] = "Figma", ["title"] = "Lead" });
        var drop = await PersonAsync(world, "Merge Person", new() { ["skills"] = "SQL\nFigma", ["title"] = "Ignored", ["joined"] = "2026-02-02" });
        var values = new Dictionary<string, string?> { ["role"] = "Designer" };
        await world.Records.AddLinkAsync(keep, "WORKS_ON", project, values);
        await world.Records.AddLinkAsync(drop, "WORKS_ON", project, values);
        await world.Records.AddLinkAsync(drop, "WORKS_ON", other, new Dictionary<string, string?> { ["role"] = "Reviewer" });
        var before = (await world.Graph.ConnectionCountsAsync()).Single(c => c.RelType == "WORKS_ON").Links;

        var result = await world.Records.MergeAsync(keep, drop, new ChangeReason("Same person entered twice"));

        Assert.Equal(1, result.LinksMoved);
        Assert.Equal(1, result.LinksDropped);
        Assert.True(result.ValuesFilled >= 2);
        var merged = (await world.Records.GetAsync("Person", keep["person:".Length..]))!;
        Assert.Equal("Lead", merged.Values["title"]);
        Assert.Equal("2026-02-02", merged.Values["joined"]);
        Assert.Equal(["Figma", "SQL"], merged.Values["skills"].Split('\n').Order());
        Assert.Null(await world.Records.GetAsync("Person", drop["person:".Length..]));

        var works = (await world.Records.LinksAsync(keep)).Single(g => g.RelType == "WORKS_ON");
        Assert.Equal(["Merge project", "Other project"], works.Links.Select(l => l.OtherName).Order());
        Assert.Equal(before - 1, (await world.Graph.ConnectionCountsAsync()).Single(c => c.RelType == "WORKS_ON").Links);

        var history = (await world.History.ForRecordAsync(keep)).First();
        Assert.Equal("Same person entered twice", history.Note);
        Assert.Contains(history.Changes, c => c.FieldKey == "joined" && c.NewValue == "2026-02-02");
        var gone = (await world.History.ForRecordAsync(drop)).First();
        Assert.Equal(history.ChangeSetId, gone.ChangeSetId);
        Assert.Contains(gone.Changes, c => c.Kind == ChangeEntityKind.Node && c.Op == ChangeOp.Delete);
    }

    [Fact]
    public async Task Merging_is_refused_whole_when_it_would_break_a_limit_and_for_different_types_or_the_same_record()
    {
        var world = await ExampleAsync();
        var teams = (await world.Records.FindAsync("Team", null, 2));
        var first = await PersonAsync(world, "Limit Person", links: [new NewLink("MEMBER_OF", teams[0].Id)]);
        var second = await PersonAsync(world, "Limit Person", links: [new NewLink("MEMBER_OF", teams[1].Id)]);

        var over = await Assert.ThrowsAsync<LinkbaseValidationException>(() => world.Records.MergeAsync(first, second));
        Assert.Contains("at most 1", over.Message);
        Assert.NotNull(await world.Records.GetAsync("Person", second["person:".Length..]));
        Assert.Equal(teams[1].Name, (await world.Records.LinksAsync(second)).Single().Links.Single().OtherName);

        var project = await ProjectAsync(world, "Not a person");
        Assert.Contains("same type", (await Assert.ThrowsAsync<LinkbaseValidationException>(() => world.Records.MergeAsync(first, project))).Message);
        Assert.Contains("two different", (await Assert.ThrowsAsync<LinkbaseValidationException>(() => world.Records.MergeAsync(first, first))).Message);
    }

    [Fact]
    public async Task Merging_a_record_into_its_own_duplicate_drops_the_link_between_them()
    {
        var world = await ExampleAsync();
        var a = await PersonAsync(world, "Pair Person");
        var b = await PersonAsync(world, "Pair Person");
        var project = await ProjectAsync(world, "Pair project");
        await world.Records.AddLinkAsync(a, "WORKS_ON", project);
        await world.Records.AddLinkAsync(b, "WORKS_ON", project);

        var result = await world.Records.MergeAsync(a, b);

        Assert.Equal(0, result.LinksMoved);
        Assert.Equal(1, result.LinksDropped);
        Assert.Single((await world.Records.LinksAsync(a)).Single(g => g.RelType == "WORKS_ON").Links);
    }

    [Fact]
    public async Task The_shortest_path_runs_either_way_and_says_when_there_is_none()
    {
        var world = await ExampleAsync();
        var person = await PersonAsync(world, "Path Person");
        var project = await ProjectAsync(world, "Path project");
        var client = $"client:{await world.Records.CreateAsync("Client", null, new RecordInput("Path client", new Dictionary<string, string?>()))}";
        await world.Records.AddLinkAsync(person, "WORKS_ON", project);
        await world.Records.AddLinkAsync(project, "FOR", client);
        var island = $"client:{await world.Records.CreateAsync("Client", null, new RecordInput("Island client", new Dictionary<string, string?>()))}";

        var path = await world.Paths.ShortestPathAsync(person, client);
        Assert.True(path.Found);
        Assert.Equal([person, project, client], path.NodeIds);
        Assert.Equal(["WORKS_ON", "FOR"], path.Edges.Select(e => e.RelType));
        Assert.Equal(2, path.Hops);

        var back = await world.Paths.ShortestPathAsync(client, person);
        Assert.Equal([client, project, person], back.NodeIds);
        Assert.Equal([project, client], [back.Edges[0].SourceId, back.Edges[0].TargetId]);

        Assert.False((await world.Paths.ShortestPathAsync(person, island)).Found);
        Assert.False((await world.Paths.ShortestPathAsync(person, client, maxHops: 1)).Found);
        Assert.Equal([person], (await world.Paths.ShortestPathAsync(person, person)).NodeIds);
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => world.Paths.ShortestPathAsync(person, "client:nope"));
    }

    [Fact]
    public async Task A_trace_steps_along_links_either_way_counts_what_lies_beyond_and_pages_a_busy_record()
    {
        var world = await ExampleAsync();
        var person = await PersonAsync(world, "Trace Person");
        var project = await ProjectAsync(world, "Trace project");
        var client = $"client:{await world.Records.CreateAsync("Client", null, new RecordInput("Trace client", new Dictionary<string, string?>()))}";
        await world.Records.AddLinkAsync(person, "WORKS_ON", project);
        await world.Records.AddLinkAsync(project, "FOR", client);

        var down = await world.Trace.StepAsync([person], TraceDirection.Downstream, null, 0, 10);
        var child = Assert.Single(down.Children);
        Assert.Equal((person, project, "WORKS_ON", true, 1), (child.ParentId, child.NodeId, child.RelType, child.Outgoing, child.Further));
        Assert.Empty(down.Remaining);

        Assert.Empty((await world.Trace.StepAsync([person], TraceDirection.Upstream, null, 0, 10)).Children);

        var both = await world.Trace.StepAsync([project], TraceDirection.Both, null, 0, 10);
        Assert.Equal([(client, true), (person, false)], both.Children.Select(c => (c.NodeId, c.Outgoing)));

        Assert.Empty((await world.Trace.StepAsync([person], TraceDirection.Downstream, ["FOR"], 0, 10)).Children);

        // A busy record is read a page at a time, and says how many are left.
        var busy = await PersonAsync(world, "Busy Person");
        for (var i = 1; i <= 5; i++)
        {
            await world.Records.AddLinkAsync(busy, "WORKS_ON", await ProjectAsync(world, $"Busy project {i}"));
        }

        var first = await world.Trace.StepAsync([busy], TraceDirection.Downstream, null, 0, 2);
        Assert.Equal(["Busy project 1", "Busy project 2"], first.Children.Select(c => c.Name));
        Assert.Equal(3, first.Remaining[busy]);
        var last = await world.Trace.StepAsync([busy], TraceDirection.Downstream, null, 4, 2);
        Assert.Equal(["Busy project 5"], last.Children.Select(c => c.Name));
        Assert.Empty(last.Remaining);

        Assert.Empty((await world.Trace.StepAsync([], TraceDirection.Both, null, 0, 10)).Children);
        await Assert.ThrowsAsync<LinkbaseValidationException>(() =>
            world.Trace.StepAsync(Enumerable.Range(0, TraceRepository.MaxParents + 1).Select(i => $"person:{i}").ToList(), TraceDirection.Both, null, 0, 10));
    }

    [Fact]
    public async Task A_links_history_and_the_changes_near_a_record_come_from_the_audit_trail()
    {
        var world = await ExampleAsync();
        var person = await PersonAsync(world, "Near Person");
        var project = await ProjectAsync(world, "Near project");
        var bystander = await PersonAsync(world, "Bystander");
        await world.Records.AddLinkAsync(person, "WORKS_ON", project, new Dictionary<string, string?> { ["role"] = "Designer" });
        var linkId = (await world.Records.LinksAsync(person)).Single(g => g.RelType == "WORKS_ON").Links.Single().Id;
        await world.Records.UpdateLinkAsync(linkId, new Dictionary<string, string?> { ["role"] = "Lead" });

        var link = await world.History.ForLinkAsync(person, "WORKS_ON", project);
        Assert.Equal(2, link.Count);
        Assert.Contains(link[0].Changes, c => c.FieldKey == "role" && c.OldValue == "Designer" && c.NewValue == "Lead");
        Assert.Contains(link[1].Changes, c => c.Op == ChangeOp.Create);

        var near = await world.History.NearbyAsync(person, DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Contains(near, c => c.Description.StartsWith("Linked: ", StringComparison.Ordinal));
        Assert.Contains(near, c => c.Description.Contains("Designer → Lead", StringComparison.Ordinal));
        Assert.Contains(near, c => c.RecordName == "Near project" && c.Description == "Added");
        Assert.DoesNotContain(near, c => c.RecordId == bystander);
        Assert.Empty(await world.History.NearbyAsync(person, DateTimeOffset.UtcNow.AddDays(1)));
    }

    [Fact]
    public async Task The_timeline_lists_records_by_date_and_counts_months_and_the_undated()
    {
        var world = await ExampleAsync();
        var fields = await world.Timeline.DateFieldsAsync();
        Assert.Contains(new DateFieldOption("Person", "joined"), fields);
        Assert.Contains(new DateFieldOption("Project", "started"), fields);
        Assert.DoesNotContain(new DateFieldOption("Person", "certified_on"), fields);

        await PersonAsync(world, "Dated One", new() { ["joined"] = "2031-03-10" });
        await PersonAsync(world, "Dated Two", new() { ["joined"] = "2031-03-02" });
        await PersonAsync(world, "Dated Three", new() { ["joined"] = "2031-05-20" });
        await PersonAsync(world, "Undated");

        var all = await world.Timeline.LoadAsync("Person", "joined", "2031-01-01", "2031-12-31");
        Assert.Equal(["Dated Three", "Dated One", "Dated Two"], all.Entries.Select(e => e.Name));
        Assert.Equal([("2031-03", 2), ("2031-05", 1)], all.Months.Select(m => (m.Month, m.Count)));
        Assert.Equal(3, all.Total);
        Assert.True(all.Undated >= 1);

        var march = await world.Timeline.LoadAsync("Person", "joined", "2031-03-01", "2031-03-31");
        Assert.Equal(2, march.Total);
        Assert.Equal(new DateOnly(2031, 3, 10), march.Entries[0].Date);
    }

    [Fact]
    public async Task As_of_hides_what_did_not_exist_yet_and_shows_values_as_they_were()
    {
        var world = await ExampleAsync();
        var person = await PersonAsync(world, "Then Person", new() { ["title"] = "Analyst" });
        var project = await ProjectAsync(world, "Then project");
        var at = await LatestAsync(world);
        await Task.Delay(250);

        await world.Records.UpdateAsync(person, TestModels.Person("Then Person", new() { ["title"] = "Director" }));
        var late = await PersonAsync(world, "Late Person");
        await world.Records.AddLinkAsync(person, "WORKS_ON", project);
        await world.Records.AddLinkAsync(late, "WORKS_ON", project);

        var subgraph = await world.Graph.SubgraphAsync([person, project, late]);
        var view = await world.Timeline.AsOfAsync(subgraph.Nodes, subgraph.Edges, at);

        Assert.Equal([late], view.MissingNodes);
        Assert.Equal(2, view.MissingEdges.Count);
        Assert.Equal("Analyst", view.Rewound[person].Properties.Single(p => p.Key == "title").Value);
        Assert.DoesNotContain(project, view.Rewound.Keys);

        var now = await world.Timeline.AsOfAsync(subgraph.Nodes, subgraph.Edges, (await LatestAsync(world)).AddSeconds(1));
        Assert.Empty(now.MissingNodes);
        Assert.Empty(now.MissingEdges);
        Assert.Empty(now.Rewound);
        Assert.NotNull(await world.Timeline.EarliestAsync());
    }

    [Fact]
    public void A_model_can_hide_home_panels_in_its_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Models:one:Name"] = "One",
            ["Models:one:Home:Hide:0"] = "growth",
            ["Models:one:Home:Hide:1"] = "Imports",
            ["Models:two:Name"] = "Two",
        }).Build();

        var catalog = new Linkbase.Core.Models.ModelCatalog(configuration, Linkbase.Domains.RegisteredDomains.Registry);

        var one = catalog.Find("one")!;
        Assert.False(one.ShowsOnHome(HomeRepository.Growth));
        Assert.False(one.ShowsOnHome(HomeRepository.Imports));
        Assert.True(one.ShowsOnHome(HomeRepository.Changes));
        Assert.True(catalog.Find("two")!.ShowsOnHome(HomeRepository.Growth));
    }
}

// The new pages and dialogs, rendered against the climbing model in a database of its own.
public sealed class EverydayUsePageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Home_draws_how_many_records_were_added_each_month()
    {
        await SeedAsync();
        var cut = RenderPage<Home>();

        Sees(cut, "Records added each month");
        Sees(cut, "home-growth-bar");
    }

    [Fact]
    public async Task Cleanup_shows_a_duplicate_group_and_merges_it_from_the_dialog()
    {
        var store = await UseClimbingStoreAsync();
        var name = $"Twin Crag {Guid.NewGuid():N}";
        var country = await ClimbingStore.AddCountryAsync(store, Unique("Country"));
        var first = await ClimbingStore.AddAsync(store, "Crag", name, null, "IN", country);
        var second = await ClimbingStore.AddAsync(store, "Crag", name.ToUpperInvariant(), null, "IN", country);
        var cut = RenderPage<Linkbase.Core.Cleanup.CleanupPage>();

        Sees(cut, name);
        Press(cut, "Merge 1 into the one kept");
        Press(Dialogs, "Merge");

        Told("Merged 1 into");
        await using var db = store.CreateDbContext();
        Assert.Single(await db.Nodes.Where(n => n.Id == first || n.Id == second).ToListAsync());
    }

    [Fact]
    public async Task Cleanup_lists_records_with_no_links()
    {
        var store = await UseClimbingStoreAsync();
        var name = $"Lonely Partner {Guid.NewGuid():N}";
        await ClimbingStore.AddAsync(store, "Partner", name);
        var cut = RenderPage<Linkbase.Core.Cleanup.CleanupPage>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[role=tab]")));
        ClickFresh(cut, () => cut.FindAll("[role=tab]").First(t => t.TextContent.Contains("No links", StringComparison.Ordinal)));

        Sees(cut, name);
    }

    [Fact]
    public async Task The_timeline_lists_ascents_by_their_date()
    {
        await SeedAsync(new DateOnly(2019, 7, 14));
        Services.GetRequiredService<NavigationManager>().NavigateTo("/timeline?type=Ascent&field=date");
        var cut = RenderPage<Linkbase.Core.Timeline.TimelinePage>();

        Sees(cut, "July 2019");
        Sees(cut, "timeline-month");
    }

    [Fact]
    public async Task The_path_dialog_finds_how_two_records_connect_and_hands_the_path_back()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var dialogs = Services.GetRequiredService<IDialogService>();
        RenderPage<ExplorePage>();
        var start = new GraphNode(place.RouteId, "Route", place.Route, []);

        var reference = await Dialogs.InvokeAsync(() => dialogs.ShowAsync<PathDialog>("How are they connected?", new DialogParameters<PathDialog> { { d => d.Start, start } }));
        Pick(Dialogs, "To", place.Crag, place.Crag);
        Press(Dialogs, "Find");

        Sees(Dialogs, "1 link apart");
        Press(Dialogs, "Show on graph");
        var result = await reference.Result;
        var path = Assert.IsType<Linkbase.Core.Paths.PathResult>(result!.Data);
        Assert.Equal([place.RouteId, place.CragId], path.NodeIds);
    }

    [Fact]
    public async Task The_trace_dialog_opens_the_links_of_a_record_and_hands_back_what_it_shows()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var dialogs = Services.GetRequiredService<IDialogService>();
        RenderPage<ExplorePage>();
        var start = new GraphNode(place.RouteId, "Route", place.Route, []);

        var reference = await Dialogs.InvokeAsync(() => dialogs.ShowAsync<TraceDialog>("Trace", new DialogParameters<TraceDialog> { { d => d.Start, start } }));

        Sees(Dialogs, place.Crag);
        // It opens two levels by default, so the crag's area is shown as well.
        Sees(Dialogs, place.Country);
        Press(Dialogs, "Show on graph (3)");
        var trace = Assert.IsType<TraceResult>((await reference.Result)!.Data);
        Assert.Equal([place.RouteId, place.CragId, place.AreaId], trace.NodeIds);
    }

    [Fact]
    public async Task The_trace_tree_is_driven_by_the_keyboard_and_traces_from_a_record_and_back()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var dialogs = Services.GetRequiredService<IDialogService>();
        RenderPage<ExplorePage>();
        var start = new GraphNode(place.RouteId, "Route", place.Route, []);
        await Dialogs.InvokeAsync(() => dialogs.ShowAsync<TraceDialog>("Trace", new DialogParameters<TraceDialog> { { d => d.Start, start } }));
        Sees(Dialogs, "Show on graph (3)");

        void Key(string key) => Dialogs.Find("#trace-tree").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = key });
        void ActiveIs(string name) => Dialogs.WaitForAssertion(() => Assert.True(Dialogs.Find(".trace-row.active").TextContent.Contains(name), Dialogs.Find("#trace-tree").InnerHtml));

        // Down to the crag, left closes it, right opens it again, and right on an open row steps into it.
        Key("ArrowDown");
        ActiveIs(place.Crag);
        Key("ArrowLeft");
        Sees(Dialogs, "Show on graph (2)");
        Key("ArrowRight");
        Sees(Dialogs, "Show on graph (3)");
        Key("ArrowRight");
        ActiveIs(place.Country);
        // Left on a row that is not open goes back up to its parent, and up and down stop at the ends.
        Key("ArrowLeft");
        ActiveIs(place.Crag);
        Key("ArrowUp");
        Key("ArrowUp");
        ActiveIs(place.Route);

        // Enter traces from the crag, which makes it the root, and Backspace goes back to the route.
        Key("ArrowDown");
        Key("Enter");
        Dialogs.WaitForAssertion(() => Assert.Contains(place.Crag, Dialogs.Find(".trace-head").TextContent));
        Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".mud-progress-linear")));
        Key("Backspace");
        Dialogs.WaitForAssertion(() => Assert.Contains(place.Route, Dialogs.Find(".trace-head").TextContent));

        // A click opens and closes a row, and a key that means nothing here changes nothing.
        ClickFresh(Dialogs, () => Dialogs.FindAll(".trace-row")[1]);
        Sees(Dialogs, "Show on graph (2)");
        Key("x");
        Sees(Dialogs, "Show on graph (2)");
    }

    [Fact]
    public async Task The_trace_dialog_follows_links_the_other_way_and_to_fewer_levels()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var dialogs = Services.GetRequiredService<IDialogService>();
        RenderPage<ExplorePage>();
        var start = new GraphNode(place.CragId, "Crag", place.Crag, []);
        await Dialogs.InvokeAsync(() => dialogs.ShowAsync<TraceDialog>("Trace", new DialogParameters<TraceDialog> { { d => d.Start, start } }));

        // Both ways from the crag reaches the route that is at it and the area it is in.
        await SetAsync(Dialogs, Dialogs.FindComponent<MudBlazor.MudSelect<TraceDirection>>().Instance.ValueChanged, TraceDirection.Both);
        Sees(Dialogs, place.Route);
        Sees(Dialogs, place.Country);

        // Upstream finds only the route, since the area is what the crag points to.
        await SetAsync(Dialogs, Dialogs.FindComponent<MudBlazor.MudSelect<TraceDirection>>().Instance.ValueChanged, TraceDirection.Upstream);
        Sees(Dialogs, place.Route);
        DoesNotSee(Dialogs, place.Country);

        // Only the first level is opened, so the route is shown but not what it links to.
        await SetAsync(Dialogs, Dialogs.FindComponent<MudBlazor.MudNumericField<int>>().Instance.ValueChanged, 1);
        Sees(Dialogs, place.Route);
    }

    [Fact]
    public async Task A_records_history_lists_its_edits_and_an_edit_can_be_reverted_after_confirming()
    {
        await UseClimbingStoreAsync();
        var records = Services.GetRequiredService<RecordRepository>();
        var name = Unique("Partner");
        var key = Guid.NewGuid().ToString("N");
        await records.CreateAsync("Partner", key, new RecordInput(name, new Dictionary<string, string?>()), new ChangeReason("Added"));
        var id = $"partner:{key}";
        await records.UpdateAsync(id, new RecordInput(name + " Jr", new Dictionary<string, string?>()), new ChangeReason("Renamed"));
        var reverted = 0;
        var cut = RenderPage<Linkbase.Core.Records.RecordHistory>(p => p
            .Add(h => h.RecordId, id)
            .Add(h => h.OnReverted, EventCallback.Factory.Create(this, () => reverted++)));

        Sees(cut, "History");
        Sees(cut, "Created.");
        Sees(cut, $"{name} → {name} Jr");
        Sees(cut, "Renamed");

        // Backing out of the confirmation reverts nothing.
        cut.FindAll("button").First(b => b.TextContent.Contains("Revert")).Click();
        Press(Dialogs, "Cancel");
        Assert.Equal(0, reverted);

        cut.FindAll("button").First(b => b.TextContent.Contains("Revert")).Click();
        Press(Dialogs, "Revert");
        cut.WaitForAssertion(() => Assert.Equal(1, reverted));
        Assert.Equal(name, (await records.GetAsync("Partner", key))!.Name);

        // The revert is in the history, and the change it undid can't be reverted a second time.
        cut.Render(p => p.Add(h => h.Version, 1));
        Sees(cut, "Reverted change");
        cut.FindAll("button").Where(b => b.TextContent.Contains("Revert")).ElementAt(1).Click();
        Press(Dialogs, "Revert");
        WaitUntil(() => Snackbar.ShownSnackbars.Any(s => s.Severity == Severity.Warning), "a refusal");
        Assert.Equal(name, (await records.GetAsync("Partner", key))!.Name);
    }
}
