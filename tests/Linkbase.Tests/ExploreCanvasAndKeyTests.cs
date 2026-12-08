using Bunit;
using Linkbase.Core.Explore;
using Linkbase.Core.Graph;
using Linkbase.Core.Paths;
using Linkbase.Core.Views;
using Linkbase.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;

namespace Linkbase.Tests;

// What the canvas reports and what the keys do on Explore, with graph.js stood in for.
[Trait("Category", "Database")]
public sealed class ExploreCanvasAndKeyTests : UiTestBase, IClassFixture<PostgresFixture>
{
    private readonly BunitJSModuleInterop _graph;

    public ExploreCanvasAndKeyTests(PostgresFixture fixture)
        : base(fixture)
    {
        _graph = JSInterop.SetupModule("./js/graph.js");
        _graph.Mode = JSRuntimeMode.Loose;
    }

    private IEnumerable<string> GraphCalls => _graph.Invocations.Safe().Select(i => i.Identifier);

    private IRenderedComponent<ExplorePage> OpenAt(ExploreState state)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(ViewState.Href(SavedViewKind.Explore, null, state.Encode()!));
        return RenderPage<ExplorePage>();
    }

    // The canvas draws the names itself, so what is on it is read from what graph.js was last handed.
    private void Draws<T>(IRenderedComponent<T> cut, string nodeId)
        where T : IComponent =>
        cut.WaitForAssertion(() => Assert.Contains(
            ((object[])_graph.Invocations.Safe().Last(i => i.Identifier == "update").Arguments[0]!).Select(n => n.ToString()),
            n => n!.Contains(nodeId, StringComparison.Ordinal)));

    private static GraphPattern RouteNamed(string name) =>
        new([new PatternNode("Route", [new PatternFilter("name", Linkbase.Core.Graph.FilterOperator.Equals, name)])], []);

    // A page showing one route, selected and drawn.
    private async Task<(IRenderedComponent<ExplorePage> Page, ClimbingStore.Place Place)> OpenOnARouteAsync()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        var cut = OpenAt(new ExploreState { Pattern = RouteNamed(place.Route) });
        cut.WaitForAssertion(() => Assert.Contains("update", GraphCalls));
        await cut.InvokeAsync(() => cut.Instance.OnNodeClicked(place.RouteId));
        Sees(cut, place.Route);
        return (cut, place);
    }

    private static Task PressAsync(IRenderedComponent<ExplorePage> cut, string key) => cut.InvokeAsync(() => cut.Instance.OnHotkey(key));

    // The key's own task finishes only when the dialog it opened is closed, so it isn't awaited.
    private Task Opening(IRenderedComponent<ExplorePage> cut, string key) => PressAsync(cut, key);

    private Task CloseDialogAsync(DialogResult result) =>
        Dialogs.InvokeAsync(() => ((IMudDialogInstance)Dialogs.FindComponent<MudDialogContainer>().Instance).Close(result));

    [Fact]
    public async Task The_r_key_traces_the_selected_record_and_draws_what_the_trace_showed()
    {
        var (cut, place) = await OpenOnARouteAsync();

        var open = Opening(cut, "r");
        Sees(Dialogs, "Show on graph (3)");
        Press(Dialogs, "Show on graph (3)");
        await open;

        Draws(cut, place.AreaId);
    }

    [Fact]
    public async Task The_w_key_asks_how_records_are_connected_and_draws_the_path_chosen()
    {
        var (cut, place) = await OpenOnARouteAsync();

        var open = Opening(cut, "w");
        Sees(Dialogs, "How are they connected?");
        await CloseDialogAsync(DialogResult.Ok(new PathResult([place.RouteId, place.CragId], [], false, 6)));
        await open;

        Draws(cut, place.CragId);
    }

    [Fact]
    public async Task The_d_and_v_keys_open_what_changed_nearby_and_the_saved_views()
    {
        var (cut, place) = await OpenOnARouteAsync();

        var changes = Opening(cut, "d");
        Sees(Dialogs, $"What changed near {place.Route}");
        await CloseDialogAsync(DialogResult.Cancel());
        await changes;
        Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".mud-dialog")));

        var views = Opening(cut, "v");
        Sees(Dialogs, "Saved views");
        await CloseDialogAsync(DialogResult.Cancel());
        await views;
    }

    [Fact]
    public async Task The_a_s_x_and_c_keys_reach_the_question_box_totals_export_and_clear()
    {
        var (cut, place) = await OpenOnARouteAsync();

        await PressAsync(cut, "a");
        await PressAsync(cut, "s");
        await PressAsync(cut, "x");
        await PressAsync(cut, "c");

        cut.WaitForAssertion(() => Assert.DoesNotContain(
            ((object[])_graph.Invocations.Safe().Last(i => i.Identifier == "update").Arguments[0]!).Select(n => n.ToString()),
            n => n!.Contains(place.RouteId, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_link_can_be_picked_on_the_canvas_and_either_end_followed()
    {
        var (cut, place) = await OpenOnARouteAsync();
        await cut.InvokeAsync(() => cut.Instance.OnNodeDoubleClicked(place.RouteId));
        Draws(cut, place.CragId);
        var edge = cut.Instance.FirstEdgeKeyForTest();

        await cut.InvokeAsync(() => cut.Instance.OnEdgeClicked(edge));
        Sees(cut, "From");
        ClickFresh(cut, () => cut.FindAll(".explore-panel a").First(a => a.TextContent.Trim() == place.Crag));
        cut.WaitForAssertion(() => Assert.Equal(place.Crag, cut.Find(".explore-panel h2").TextContent.Trim()));

        // The switch redraws the links with their values.
        var drawn = GraphCalls.Count(c => c == "update");
        var values = cut.FindComponents<MudSwitch<bool>>().First(s => s.Instance.Label!.Contains("on links", StringComparison.Ordinal)).Instance;
        await cut.InvokeAsync(() => values.ValueChanged.InvokeAsync(true));
        cut.WaitForAssertion(() => Assert.True(GraphCalls.Count(c => c == "update") > drawn));
    }

    [Fact]
    public async Task A_right_click_opens_a_menu_that_closes_when_the_view_moves_or_escape_is_pressed()
    {
        var (cut, place) = await OpenOnARouteAsync();

        await cut.InvokeAsync(() => cut.Instance.OnNodeRightClicked(place.RouteId, 10, 10));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".explore-menu")));
        await cut.InvokeAsync(cut.Instance.OnViewportChanged);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".explore-menu")));
        await cut.InvokeAsync(cut.Instance.OnViewportChanged);

        await cut.InvokeAsync(() => cut.Instance.OnNodeRightClicked(place.RouteId, 10, 10));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".explore-menu")));
        await PressAsync(cut, "Escape");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".explore-menu")));

        await cut.InvokeAsync(cut.Instance.OnBackgroundClicked);
        Sees(cut, "Click a node for its details");
    }

    [Fact]
    public async Task The_model_view_opens_a_types_records_with_e_or_a_double_click()
    {
        var store = await UseClimbingStoreAsync();
        await ClimbingStore.AddPlaceAsync(store);
        var cut = OpenAt(new ExploreState { Model = true });
        cut.WaitForAssertion(() => Assert.Contains("update", GraphCalls));

        await cut.InvokeAsync(() => cut.Instance.OnNodeClicked("model:Crag"));
        var drawn = GraphCalls.Count(c => c == "update");
        await PressAsync(cut, "e");
        cut.WaitForAssertion(() => Assert.True(GraphCalls.Count(c => c == "update") > drawn));

        var again = OpenAt(new ExploreState { Model = true });
        again.WaitForAssertion(() => Assert.NotEmpty(again.FindAll(".explore-panel")));
        await again.InvokeAsync(() => again.Instance.OnNodeDoubleClicked("model:Area"));
    }

    [Fact]
    public async Task A_ranked_searchs_row_selects_its_record_and_an_empty_one_says_so()
    {
        var store = await UseClimbingStoreAsync();
        var place = await ClimbingStore.AddPlaceAsync(store);
        GraphPattern Ranked(string route) => new(
            [new PatternNode("Route", [new PatternFilter("name", Linkbase.Core.Graph.FilterOperator.Equals, route)]), new PatternNode("Crag", [])],
            [new PatternRel("AT", true)])
        {
            Rank = new PatternRank(Group: 1, Count: 0, Top: 3),
        };

        var cut = OpenAt(new ExploreState { Pattern = Ranked(place.Route) });
        Sees(cut, "Ranking of the search");
        await cut.InvokeAsync(cut.Instance.OnBackgroundClicked);
        ClickFresh(cut, () => cut.FindAll("td a").First(a => a.TextContent.Trim() == place.Crag));
        cut.WaitForAssertion(() => Assert.Equal(place.Crag, cut.Find(".explore-panel h2").TextContent.Trim()));

        OpenAt(new ExploreState { Pattern = Ranked(Unique("No such route")) });
        Told("Nothing matches that search.");
    }

    [Fact]
    public async Task A_link_to_the_view_can_be_copied_or_is_pointed_to_when_the_browser_refuses()
    {
        var (cut, _) = await OpenOnARouteAsync();
        var copy = JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true);
        copy.SetVoidResult();

        Press(cut, "Copy link");
        Told("Link copied.");

        copy.SetException(new JSException("not allowed"));
        Press(cut, "Copy link");
        Told("The link is in the address bar.");
    }
}
