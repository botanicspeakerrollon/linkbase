using Bunit;
using Linkbase.Core.Explore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Linkbase.Tests;

// Keys that act on a selection or on what is shown do nothing when there is neither, and open no dialog.
[Trait("Category", "Database")]
public sealed class ExploreKeyGuardTests : UiTestBase, IClassFixture<PostgresFixture>
{
    public ExploreKeyGuardTests(PostgresFixture fixture)
        : base(fixture) => JSInterop.SetupModule("./js/graph.js").Mode = JSRuntimeMode.Loose;

    [Fact]
    public async Task With_nothing_shown_or_selected_the_keys_that_need_one_do_nothing()
    {
        await UseClimbingStoreAsync();
        var cut = RenderPage<ExplorePage>();

        foreach (var key in new[] { "t", "x", "c", "e", "s", "a", "w", "r", "d", "o", "Delete", "Escape", "unknown" })
        {
            await cut.InvokeAsync(() => cut.Instance.OnHotkey(key));
        }

        Assert.Empty(Dialogs.FindAll(".mud-dialog"));
        Assert.Empty(Snackbar.ShownSnackbars);
    }
}
