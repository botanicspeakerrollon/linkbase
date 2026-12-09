using System.Reflection;
using Bunit;
using Linkbase.Core.Explore;
using Linkbase.Core.Graph;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace Linkbase.Tests;

// The search box asks the database for matching values and properties as a word is typed. These check that it waits for the
// typing to pause, so a word costs the database one lookup and not one per key. See "Many circuits at once" in
// docs/performance.md, where 70% of the database's time was these lookups.
public sealed class SearchBarLookupTests : BunitContext
{
    // A graph repository that answers every question with nothing and remembers what it was asked.
    public class CountingGraph : DispatchProxy
    {
        public List<string> Asked { get; } = [];

        // Makes the lookups fail as a database that times out would.
        public bool Fail { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IGraphRepository.MatchPropertiesAsync))
            {
                lock (Asked)
                {
                    Asked.Add((string)args![1]!);
                }

                if (Fail)
                {
                    return Task.FromException<IReadOnlyList<PropertyMatch>>(new TimeoutException("Timeout during connection attempt"));
                }
            }

            // Task<IReadOnlyList<T>> comes back empty, anything else with a default.
            var result = targetMethod.ReturnType.GetGenericArguments()[0];
            var value = result.IsGenericType && result.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                ? Array.CreateInstance(result.GetGenericArguments()[0], 0)
                : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [value]);
        }

        public int Count
        {
            get
            {
                lock (Asked)
                {
                    return Asked.Count;
                }
            }
        }
    }

    private static readonly GraphSchema Schema = new(
        [new GraphConnection("Crag", "HAS", "Route")],
        [new GraphPropertyInfo("Crag", "name", GraphValueType.Text), new GraphPropertyInfo("Route", "name", GraphValueType.Text)]);

    private (IRenderedComponent<PatternSearchBar> Bar, CountingGraph Graph) Render(TimeSpan delay)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        var graph = (CountingGraph)DispatchProxy.Create<IGraphRepository, CountingGraph>();
        Services.AddSingleton((IGraphRepository)graph);
        Services.AddSingleton(Linkbase.Domains.RegisteredDomains.Registry);
        Services.AddSingleton<GraphStyles>();
        var bar = Render<PatternSearchBar>(p => p.Add(b => b.Schema, Schema).Add(b => b.LookupDelay, delay));
        return (bar, graph);
    }

    // Every key goes in before the first lookup could start, like a quick typist.
    private static async Task TypeAsync(IRenderedComponent<PatternSearchBar> bar, string word)
    {
        var input = bar.Find("input[aria-label='Search phrase']");
        var keys = Enumerable.Range(1, word.Length).Select(n => input.InputAsync(new ChangeEventArgs { Value = word[..n] })).ToList();
        await Task.WhenAll(keys);
    }

    [Fact]
    public async Task A_word_typed_quickly_asks_the_database_once_when_it_is_finished()
    {
        var (bar, graph) = Render(TimeSpan.FromMilliseconds(150));
        await TypeAsync(bar, "payment");

        Assert.Equal(["payment"], graph.Asked);
        bar.WaitForAssertion(() => Assert.Contains(bar.FindAll("[role=option]"), o => o.TextContent.Contains("Search everything for \"payment\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void Suggestions_the_page_already_knows_show_without_waiting()
    {
        var (bar, graph) = Render(TimeSpan.FromSeconds(30));

        // Not awaited: the handler is still waiting out the delay, which is the point.
        _ = bar.Find("input[aria-label='Search phrase']").InputAsync(new ChangeEventArgs { Value = "cra" });

        bar.WaitForAssertion(() => Assert.Contains(bar.FindAll("[role=option]"), o => o.TextContent.Contains("Crag", StringComparison.Ordinal)));
        Assert.Equal(0, graph.Count);
    }

    [Fact]
    public async Task A_lookup_the_database_cannot_answer_leaves_the_known_suggestions_and_does_not_throw()
    {
        var (bar, graph) = Render(TimeSpan.Zero);
        graph.Fail = true;

        // An exception out of the handler would reach the test here, and in the app would end the person's circuit.
        await bar.Find("input[aria-label='Search phrase']").InputAsync(new ChangeEventArgs { Value = "payment" });

        Assert.Equal(["payment"], graph.Asked);
        Assert.Contains(bar.FindAll("[role=option]"), o => o.TextContent.Contains("Search everything for \"payment\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(TimeoutException), true)]
    [InlineData(typeof(System.Data.Common.DbException), true)]
    [InlineData(typeof(OperationCanceledException), false)]
    [InlineData(typeof(ArgumentException), false)]
    public void Only_a_database_that_did_not_answer_counts_as_trouble(Type type, bool trouble)
    {
        Exception exception = type == typeof(System.Data.Common.DbException) ? new FakeDbException() : (Exception)Activator.CreateInstance(type)!;

        Assert.Equal(trouble, DatabaseTrouble.Is(exception));

        // Entity Framework wraps a failure it retried, so what is inside counts.
        Assert.Equal(trouble, DatabaseTrouble.Is(new InvalidOperationException("transient", exception)));
    }

    [Fact]
    public void A_plain_error_is_not_trouble()
    {
        Assert.False(DatabaseTrouble.Is(new InvalidOperationException("a bug")));
    }

    private sealed class FakeDbException : System.Data.Common.DbException;

    [Fact]
    public async Task With_no_delay_every_key_after_the_first_asks()
    {
        var (bar, graph) = Render(TimeSpan.Zero);
        var input = bar.Find("input[aria-label='Search phrase']");
        foreach (var n in Enumerable.Range(1, 7))
        {
            await input.InputAsync(new ChangeEventArgs { Value = "payment"[..n] });
        }

        Assert.Equal(6, graph.Count);
    }
}
