using Bunit;
using Linkbase.Core.Explore;
using Linkbase.Core.Graph;
using Linkbase.Core.History;
using Linkbase.Core.Records;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// "What changed near here" from Explore: the dialog that lists changes to a record and its neighbours since a date.
[Trait("Category", "Database")]
public sealed class NearbyChangesDialogTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task OpenAsync(GraphNode node)
    {
        RenderPage<MudText>();
        var dialogs = Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<NearbyChangesDialog> { { d => d.Node, node } };
        await Dialogs.InvokeAsync(() => dialogs.ShowAsync<NearbyChangesDialog>("What changed near here", parameters));
    }

    [Fact]
    public async Task A_change_to_the_record_is_listed_with_its_reason_and_the_dialog_closes()
    {
        await UseClimbingStoreAsync();
        var name = Unique("Partner");
        var records = Services.GetRequiredService<RecordRepository>();
        var key = await records.CreateAsync("Partner", null, new RecordInput(name, new Dictionary<string, string?>()), new ChangeReason("Met at the wall"));

        await OpenAsync(new GraphNode($"partner:{key}", "Partner", name, []));

        Sees(Dialogs, "Since");
        Sees(Dialogs, "Added");
        Sees(Dialogs, "Met at the wall");
        Sees(Dialogs, name);
        Press(Dialogs, "Close");
        DoesNotSee(Dialogs, "Met at the wall");
    }

    [Fact]
    public async Task A_record_with_no_recent_changes_says_so()
    {
        var store = await UseClimbingStoreAsync();
        var name = Unique("Partner");
        var id = await ClimbingStore.AddAsync(store, "Partner", name);

        await OpenAsync(new GraphNode(id, "Partner", name, []));

        Sees(Dialogs, $"Nothing has changed near {name} since then.");
    }
}
