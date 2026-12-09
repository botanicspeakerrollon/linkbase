using Linkbase.Core.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using MudBlazor;
using Linkbase.Data;
using Linkbase.Core.Graph;
using Linkbase.Core.Views;
using FilterOperator = Linkbase.Core.Graph.FilterOperator;

namespace Linkbase.Core.Explore;

public partial class ExplorePage
{
    private const int ExpansionLimit = 100;

    private ElementReference _canvas;
    private IJSObjectReference? _module;
    private DotNetObjectReference<ExplorePage>? _self;
    private GraphSchema? _schema;
    private GraphPattern? _lastPattern;
    private readonly PatternPaging _paging = new();
    private ContextMenu? _menu;
    private string? _loadError;
    private ExploreView _view = ExploreView.Graph;
    private bool _table => _view == ExploreView.Table;
    private bool _cards => _view == ExploreView.Cards;
    private bool _covered => _view != ExploreView.Graph;
    private IJSObjectReference? _hotkeys;
    private int _hotkeyHandle;
    private IJSObjectReference? _download;

    // The keys this page handles. The layout handles the ones that work everywhere.
    private static readonly string[] Hotkeys = ["t", "x", "f", "c", "n", "p", "e", "s", "v", "a", "w", "r", "d", "o", "Delete", "Escape"];

    // Totals of the number properties over every match of the last search, shown in a panel on request.
    private bool _summaryOpen;
    private IReadOnlyList<PropertySummary>? _summary;

    private static string Figure(decimal? value) =>
        value is { } v ? v.ToString("#,##0.##", System.Globalization.CultureInfo.InvariantCulture) : "–";

    private static string Figure(long value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private async Task ToggleSummaryAsync()
    {
        _summaryOpen = !_summaryOpen && _lastPattern is not null;
        SyncAddress();
        await LoadSummaryAsync();
    }

    private async Task LoadSummaryAsync()
    {
        _summary = null;
        if (!_summaryOpen || _lastPattern is null)
        {
            return;
        }

        try
        {
            _summary = await Graph.SummarisePatternAsync(_lastPattern, _schema!);
        }
        catch (LinkbaseValidationException ex)
        {
            Snackbar.Add(ex.Message, Severity.Warning);
            _summary = [];
        }
    }

    // Set when the keyboard picks a node in the table, so its row is scrolled to once it's drawn.
    private bool _revealRow;

    // The visible graph lives here. The JavaScript module only draws it and reports clicks.
    private readonly CanvasGraph _shown = new();
    private sealed record ContextMenu(GraphNode Node, double X, double Y, IReadOnlyList<RelationshipCount> Counts);

    private IReadOnlyList<GraphEdge> _edges = [];
    private GraphNode? _selectedNode;
    private GraphEdge? _selectedEdge;
    private bool _showingModel;

    // Whether links are drawn with their values (or, in the model, their attribute names) as well as their type.
    private bool _linkValues = true;

    // What the model view knows about each kind of link, for the panel and the labels.
    private Dictionary<(string From, string Rel, string To), (long Links, IReadOnlyList<string> Attributes)> _modelLinks = [];

    // Selecting a node deselects the link and the other way round, so the panel shows one thing.
    private GraphNode? _selected
    {
        get => _selectedNode;
        set
        {
            _selectedNode = value;
            _selectedEdge = null;
        }
    }

    private List<string> _relTypes = [];
    private readonly List<PatternFilter> _propertyFilters = [];
    private string? _filterKey;
    private FilterOperator _filterOperator;
    private string? _filterValue;

    // While an "as of" day is chosen, what didn't exist yet stays in _shown (so clearing the day brings it back) but isn't shown.
    private readonly AsOfState _asOf = new();

    // What is shown on the chosen day: records that existed then, with the names and values they had.
    private IEnumerable<GraphNode> VisibleNodes => _shown.Values.Where(n => !_asOf.View.MissingNodes.Contains(n.Id))
        .Select(n => _asOf.View.Rewound.TryGetValue(n.Id, out var then) ? n with { Name = then.Name, Properties = then.Properties } : n);

    private IEnumerable<GraphEdge> VisibleEdges => _edges.Where(e => !_asOf.View.MissingEdges.Contains(e.Key));

    private string ShownName(GraphNode node) => _asOf.View.Rewound.TryGetValue(node.Id, out var then) ? then.Name : node.Name;

    private IReadOnlyList<GraphProperty> ShownProperties(GraphNode node) => _asOf.View.Rewound.TryGetValue(node.Id, out var then) ? then.Properties : node.Properties;

    // Whether a property is an image field's, so the panel draws it.
    private bool IsImage(GraphNode node, GraphProperty property) =>
        _schema?.Properties.Any(p => p.Label == node.Label && p.Key == property.Key && p.Type == GraphValueType.Image) == true;

    private int HistoryDays => _asOf.HistoryDays(Time.LocalToday());

    private int SliderValue => _asOf.SliderValue(Time.LocalToday());

    private async Task ChooseAsOfAsync(DateTime? day)
    {
        _asOf.Choose(day, Time.LocalToday());
        await DrawAsync(null);
    }

    private Task SlideAsync(int days) => ChooseAsOfAsync(_asOf.DayAt(days));

    private async Task RefreshAsOfAsync()
    {
        _asOf.View = _asOf.Day is { } day && !_showingModel
            ? await Times.AsOfAsync(_shown.Values.ToList(), _edges, Time.ToInstant(day.Date.AddDays(1)))
            : Linkbase.Core.Timeline.AsOfView.None;
        if (_selected is { } selected && _asOf.View.MissingNodes.Contains(selected.Id))
        {
            _selected = null;
        }
    }

    private GraphFilter Filter => new()
    {
        RelTypes = _relTypes.ToList(),
        Properties = _propertyFilters.ToList(),
    };

    private GraphValueType FilterKeyType =>
        _schema!.Properties.First(p => p.Key == _filterKey).Type;

    private void ChooseFilterKey(string? key)
    {
        _filterKey = key;
        _filterValue = null;
        _filterOperator = key is null ? default : PatternBuilder.OperatorsFor(FilterKeyType).First();
    }

    private void AddFilter()
    {
        _propertyFilters.Add(new PatternFilter(_filterKey!, _filterOperator, _filterValue!.Trim()));
        ChooseFilterKey(null);
        SyncAddress();
    }

    private void RemoveFilter(MudChip<string> chip)
    {
        _propertyFilters.RemoveAll(f => FilterText(f) == chip.Value);
        SyncAddress();
    }

    private void ChooseRelTypes(IEnumerable<string>? relTypes)
    {
        _relTypes = relTypes?.ToList() ?? [];
        SyncAddress();
    }

    private static string FilterText(PatternFilter filter) =>
        $"{filter.Key} {PatternBuilder.OperatorText(filter.Operator)} {filter.Value}";

    // Counts the things in flight, so a bar shows while the page is working. It starts at 1 for the first load, which
    // includes reading the schema and fetching the graph libraries before any address is applied.
    private int _busyDepth = 1;

    private bool Busy => _busyDepth > 0;

    private async Task WithBusyAsync(Func<Task> work)
    {
        if (_busyDepth++ == 0)
        {
            await InvokeAsync(StateHasChanged);
        }

        try
        {
            await work();
        }
        catch (Exception ex) when (DatabaseTrouble.Is(ex))
        {
            Log.LogWarning(ex, "Explore couldn't reach the database.");
            Snackbar.Add(DatabaseTrouble.Message, Severity.Warning);
        }
        finally
        {
            if (--_busyDepth == 0)
            {
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            if (_revealRow && _hotkeys is not null)
            {
                _revealRow = false;
                await _hotkeys.InvokeVoidAsync("scrollIntoView", ".explore-table-selected, .explore-card-selected");
            }

            return;
        }

        try
        {
            await FirstRenderAsync();
        }
        catch (Exception ex) when (DatabaseTrouble.Is(ex))
        {
            // Without the schema there is nothing to search with, so the page says why and can be reloaded.
            Log.LogWarning(ex, "Explore couldn't reach the database to open.");
            _loadError = DatabaseTrouble.Message;
        }
        finally
        {
            _busyDepth--;
            StateHasChanged();
        }
    }

    private async Task FirstRenderAsync()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _schema = await Graph.SchemaAsync();
        var schemaMs = clock.ElapsedMilliseconds;
        _asOf.HistoryStart = await Times.EarliestAsync();
        var historyMs = clock.ElapsedMilliseconds - schemaMs;

        // The search bar can work before the graph libraries finish loading from the CDN.
        StateHasChanged();
        _self = DotNetObjectReference.Create(this);
        try
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/graph.js");
            await _module.InvokeVoidAsync("create", _canvas, _self, _schema.Labels.Select(label => Styles.For(label, _schema)).Concat(_schema.Labels.SelectMany(Styles.KindStylesOf)).ToList());
        }
        catch (JSException ex)
        {
            _loadError = $"The graph can't be drawn: {ex.Message}";
        }

        // Shortcuts are a convenience, so the page works without them.
        try
        {
            _hotkeys = await JS.InvokeAsync<IJSObjectReference>("import", "./js/hotkeys.js");
            _hotkeyHandle = await _hotkeys.InvokeAsync<int>("register", _self, Hotkeys);
        }
        catch (JSException)
        {
            _hotkeys = null;
        }

        var scriptsMs = clock.ElapsedMilliseconds - schemaMs - historyMs;
        _ready = true;
        StateHasChanged();

        // The page was opened from a permalink or a saved view.
        if (View != _addressed)
        {
            await ApplyAddressAsync(View);
            StateHasChanged();
        }

        Log.LogInformation("Explore first load took {Total} ms: schema {Schema} ms, history {History} ms, scripts {Scripts} ms, then the address.",
            clock.ElapsedMilliseconds, schemaMs, historyMs, scriptsMs);
    }

    // A link read from the clicked node's end, named by the relationship's inverse where it has one.
    private string RelText(RelationshipCount count) =>
        PatternBuilder.RelText(count.RelType, count.Outgoing, _schema is { } schema ? RelationshipNames.InverseOf(schema.Inverses, count.RelType) : null);

    // Replaces the canvas with the model itself: one node per type and one link per kind of relationship.
    private Task ShowModelAsync() => WithBusyAsync(ShowModelCoreAsync);

    private async Task ShowModelCoreAsync()
    {
        var schema = await Graph.SchemaAsync();
        var counts = await Graph.NodeCountsAsync();
        var linkCounts = (await Graph.ConnectionCountsAsync()).ToDictionary(c => (c.SourceLabel, c.RelType, c.TargetLabel), c => c.Links);
        long LinksOf(GraphConnection c) => linkCounts.GetValueOrDefault((c.SourceLabel, c.RelType, c.TargetLabel));
        ForgetCanvas();
        foreach (var label in schema.Labels)
        {
            var fields = schema.Properties.Where(p => p.Label == label).Select(p => GraphStyle.PropertyTitle(p.Key).ToLowerInvariant()).Distinct();
            var links = schema.Connections
                .Where(c => c.SourceLabel == label || c.TargetLabel == label)
                .Select(c => (c.SourceLabel == label
                        ? $"{PatternBuilder.RelText(c.RelType, true, RelationshipNames.InverseOf(schema.Inverses, c.RelType))} {c.TargetLabel}"
                        : $"{PatternBuilder.RelText(c.RelType, false, RelationshipNames.InverseOf(schema.Inverses, c.RelType))} {c.SourceLabel}")
                    + $" ({LinksOf(c).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})");
            var id = GraphNode.ModelPrefix + label;
            _shown.Set(new GraphNode(id, label, label,
            [
                new GraphProperty("nodes", counts.GetValueOrDefault(label).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)),
                new GraphProperty("properties", string.Join(", ", fields)),
                new GraphProperty("links", string.Join(", ", links)),
            ]));
        }

        var attributes = await Graph.LinkAttributeNamesAsync();
        _modelLinks = schema.Connections.ToDictionary(
            c => (c.SourceLabel, c.RelType, c.TargetLabel),
            c => (LinksOf(c), attributes.GetValueOrDefault((c.SourceLabel, c.RelType, c.TargetLabel)) ?? []));
        _edges = schema.Connections
            .Select(c => new GraphEdge(GraphNode.ModelPrefix + c.SourceLabel, GraphNode.ModelPrefix + c.TargetLabel, c.RelType, $"{c.RelType} ({GraphStyle.Compact(LinksOf(c))})"))
            .ToList();
        _showingModel = true;
        _lastPattern = null;
        await DrawAsync(null);
    }

    private Task ShowTypeAsync(string label) => RunPatternAsync(new GraphPattern([new PatternNode(label, [])], []));

    private void ForgetCanvas()
    {
        _shown.Clear();
        _summaryOpen = false;
        _summary = null;
        _ranking = null;
        _edges = [];
        _modelLinks = [];
        _selected = null;
        _menu = null;
        _showingModel = false;
    }

    private PatternSearchBar? _searchBar;
    private AskBox? _askBox;

    // An answer to a question goes into the search bar as well as running, so people can see the pattern and change it.
    private async Task RunAnswerAsync(GraphPattern pattern)
    {
        _searchBar?.ShowPattern(pattern);
        await RunPatternAsync(pattern);
    }

    private Task RunPatternAsync(GraphPattern pattern) => WithBusyAsync(() => RunPatternCoreAsync(pattern));

    private async Task RunPatternCoreAsync(GraphPattern pattern)
    {
        if (_showingModel)
        {
            ForgetCanvas();
        }

        _lastPattern = pattern;
        _paging.Reset();
        _ranking = null;
        if (pattern.Rank is null)
        {
            await AddPatternResultsAsync();
        }
        else
        {
            await ShowRankingAsync();
        }

        await LoadSummaryAsync();
    }

    // The ranking of the last search, when it asked for one: the groups with the most distinct matches, most first.
    private IReadOnlyList<RankedNode>? _ranking;

    private async Task LoadRankingAsync()
    {
        _ranking = null;
        if (_lastPattern?.Rank is null)
        {
            return;
        }

        try
        {
            _ranking = await Graph.RankPatternAsync(_lastPattern, _schema!);
        }
        catch (LinkbaseValidationException ex)
        {
            Snackbar.Add(ex.Message, Severity.Warning);
            _ranking = [];
        }
    }

    // A ranked search puts the winners on the canvas, not every match; expanding a node from there shows how it got its count.
    private async Task ShowRankingAsync()
    {
        await LoadRankingAsync();
        if (_ranking is not { Count: > 0 })
        {
            Snackbar.Add("Nothing matches that search.", Severity.Info);
            return;
        }

        var found = await Graph.SubgraphAsync(_ranking.Select(r => r.NodeId).ToList());
        foreach (var node in found.Nodes)
        {
            _shown.TryAdd(node);
        }

        _selected = _shown.Find(_ranking[0].NodeId);
        await RefreshEdgesAndDrawAsync(anchorId: null);
        await SelectOnCanvasAsync(_selected?.Id);
    }

    private async Task SelectRankedAsync(RankedNode ranked)
    {
        if (_shown.TryGetValue(ranked.NodeId, out var node))
        {
            await SelectFromTableAsync(node);
        }
    }

    // What the ranking counts, named from the pattern: the type at that position, or "records" for any.
    private string RankSentence => _lastPattern is null ? "" : PatternRankText.Describe(_lastPattern);

    private string RankCounted => _lastPattern?.Rank is { } rank && _lastPattern.Nodes[rank.Count].Label is { } label ? label : "record";

    // The panel's column heading says what the figure is, in the same words as the sentence above it.
    private string RankColumn => _lastPattern is { Rank: { } rank } ? PatternRankText.Column(_lastPattern) : "";

    private string RankGrouped => _lastPattern?.Rank is { } rank && _lastPattern.Nodes[rank.Group].Label is { } label ? label : "record";

    private Task ShowMorePatternAsync() => WithBusyAsync(AddPatternResultsAsync);

    private async Task AddPatternResultsAsync()
    {
        try
        {
            var result = await Graph.RunPatternAsync(_lastPattern!, _schema!, ExpansionLimit, _paging.Offset);
            _paging.Advance(ExpansionLimit, result.Remaining);
            if (result.NodeIds.Count == 0)
            {
                Snackbar.Add("Nothing matches that search.", Severity.Info);
                return;
            }

            var found = await Graph.SubgraphAsync(result.NodeIds);
            foreach (var node in found.Nodes)
            {
                _shown.TryAdd(node);
            }

            _selected = found.Nodes.Count == 1 ? found.Nodes[0] : _selected;
            await RefreshEdgesAndDrawAsync(anchorId: null);
            await SelectOnCanvasAsync(_selected?.Id);
        }
        catch (LinkbaseValidationException ex)
        {
            Snackbar.Add(ex.Message, Severity.Warning);
        }
    }

    private string ChipStyle(string label) =>
        GraphStyle.ChipStyle(Styles.For(label, _schema).Color);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_hotkeys is not null)
            {
                await _hotkeys.InvokeVoidAsync("unregister", _hotkeyHandle);
                await _hotkeys.DisposeAsync();
            }

            if (_download is not null)
            {
                await _download.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser has already gone.
        }

        if (_module is not null)
        {
            try
            {
                await _module.InvokeVoidAsync("destroy");
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The browser has already gone, so there's nothing left to clean up.
            }
        }

        _self?.Dispose();
    }
}
