using System.Buffers.Text;
using System.Text;
using Linkbase.Core;
using Microsoft.Playwright;

namespace Linkbase.Tests;

// The record list in a real browser: sorting is a click that rewrites the address and reloads the table, and the totals
// arrive after the page has first been drawn.
[Trait("Category", "Browser")]
public sealed class RecordListBrowserTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_column_heading_sorts_one_way_then_the_other_and_then_not_at_all_and_each_click_happens_once()
    {
        var store = await ClimbingStore.CreateAsync(fixture);
        var url = await RunningApp.StartAsync(store.ConnectionString);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await ChromiumLauncher.LaunchAsync(playwright);
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1400, Height = 900 } });

        await page.GotoAsync($"{url}/data/Crag", new() { WaitUntil = WaitUntilState.NetworkIdle });

        // A click made before the circuit is attached is lost. See BrowserTests.
        await page.WaitForFunctionAsync("() => performance.getEntriesByType('resource').some(e => e.name.includes('/js/hotkeys'))");
        var changes = 0;
        page.FrameNavigated += (_, _) => changes++;

        async Task ClickAsync(string heading, string expected)
        {
            changes = 0;
            await page.Locator("th .mud-table-sort-label", new() { HasTextString = heading }).ClickAsync();
            for (var attempt = 0; attempt < 100 && State(page.Url) != expected; attempt++)
            {
                await page.WaitForTimeoutAsync(100);
            }

            // A second's quiet: a loop changes the address hundreds of times in this long.
            await page.WaitForTimeoutAsync(1000);
            Assert.Equal(expected, State(page.Url));
            Assert.Equal(1, changes);
        }

        await ClickAsync("Name", """{"sort":"name","descending":false}""");
        await ClickAsync("Name", """{"sort":"name","descending":true}""");
        await ClickAsync("Name", "");
        await ClickAsync("Name", """{"sort":"name","descending":false}""");
        await ClickAsync("Key", """{"sort":"key","descending":false}""");
    }

    [Fact]
    public async Task Label_all_says_how_many_records_the_list_matches()
    {
        var connection = await fixture.CreateModelDatabaseAsync("SELECT 1");
        await TestModels.LoadAsync(new ModelFactory(connection), RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var url = await RunningApp.StartAsync(connection);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await ChromiumLauncher.LaunchAsync(playwright);
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1400, Height = 900 } });

        await page.GotoAsync($"{url}/data/Project", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.Locator("tbody td a").First).ToBeVisibleAsync();
        var rows = await page.Locator("tbody td a").CountAsync();

        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = $"Label all {rows}…" })).ToBeEnabledAsync();
    }

    private static string State(string address)
    {
        var query = new Uri(address).Query;
        return query.Length == 0 ? "" : Encoding.UTF8.GetString(Base64Url.DecodeFromChars(query.AsSpan("?v=".Length)));
    }
}
