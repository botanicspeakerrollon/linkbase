using Bunit;
using Linkbase.Components.Layout;
using Linkbase.Core;
using Linkbase.Core.Records;
using Linkbase.Core.Watching;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// What the notifications page says about each kind of change (INT-5), and driving it by keyboard.
[Trait("Category", "Database")]
public sealed class NotificationsPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<WatchRepository>();
        return factory;
    }

    private static async Task NotifyAsync(ModelFactory factory, long eventId, string nodeId, string kind, string op, string? rel = null, string? other = null)
    {
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO watch_notification (user_id, node_id, change_event_id, ordinal, kind, op, fields, rel, other_id) VALUES ('test.user', {nodeId}, {eventId}, 0, {kind}, {op}, '', {rel}, {other})");
    }

    private static Task KeyAsync(IRenderedComponent<NotificationsPage> cut, string key) =>
        cut.InvokeAsync(() => cut.FindComponent<PageHotkeys>().Instance.OnHotkey(key));

    [Fact]
    public async Task Each_kind_of_change_is_described_without_its_values()
    {
        var factory = await ConsultancyAsync();
        await NotifyAsync(factory, 1, "project:pr2", "node", "create");
        await NotifyAsync(factory, 2, "project:pr2", "node", "update");
        await NotifyAsync(factory, 3, "project:gone", "node", "delete");
        await NotifyAsync(factory, 4, "project:pr2", "link", "create", "FOR", "project:pr1");
        await NotifyAsync(factory, 5, "project:pr2", "link", "delete", "USES", "project:gone");
        await NotifyAsync(factory, 6, "project:pr2", "link", "update", "LEADS", "project:gone");

        var cut = RenderPage<NotificationsPage>();

        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll("tr[data-notification]").Count));
        var said = cut.FindAll("tr[data-notification] td:nth-child(2)").Select(c => c.TextContent.Trim()).ToList();
        Assert.Equal("Link changed: LEADS a record you can't see", said[0]);
        Assert.Equal("Link removed: USES a record you can't see", said[1]);
        Assert.StartsWith("Link added: FOR ", said[2]);
        Assert.DoesNotContain("can't see", said[2]);
        Assert.Equal(["Deleted", "Changed", "Created"], said.Skip(3));
        // A record that is gone is named by its id and isn't a link.
        var gone = cut.FindAll("tr[data-notification] td:first-child")[3];
        Assert.Equal("project:gone", gone.TextContent.Trim());
        Assert.Empty(gone.QuerySelectorAll("a"));
    }

    [Fact]
    public async Task One_notice_can_be_marked_read_and_the_keys_filter_and_mark_the_rest()
    {
        var factory = await ConsultancyAsync();
        await NotifyAsync(factory, 1, "project:pr2", "node", "create");
        await NotifyAsync(factory, 2, "project:pr2", "node", "update");
        var cut = RenderPage<NotificationsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tr.notification-unread").Count));

        ClickFresh(cut, () => Control(cut, "Mark read"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tr.notification-unread")));

        await KeyAsync(cut, "u");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tr[data-notification]")));

        await KeyAsync(cut, "m");
        Sees(cut, "Nothing unread.");

        await KeyAsync(cut, "u");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tr.notification-read").Count));
        Assert.True(Control(cut, "Mark all read (m)").HasAttribute("disabled"));
    }

    [Fact]
    public async Task With_nothing_watched_the_page_says_how_to_start()
    {
        await ConsultancyAsync();

        var cut = RenderPage<NotificationsPage>();

        Sees(cut, "Nothing yet.");
        Sees(cut, "You aren't watching anything in this model.");
    }

    [Fact]
    public async Task Someone_not_signed_in_is_asked_to_sign_in()
    {
        var factory = await ConsultancyAsync();
        await NotifyAsync(factory, 1, "project:pr2", "node", "create");
        TestUser.Id = null;

        var cut = RenderPage<NotificationsPage>();

        Sees(cut, "Sign in to watch records");
        Assert.Empty(cut.FindAll("tr[data-notification]"));
        var watches = Services.GetRequiredService<WatchRepository>();
        await watches.MarkAllReadAsync();
        await watches.MarkReadAsync(1);
        TestUser.Id = "test.user";
        Assert.Equal(1, await watches.UnreadCountAsync());
    }
}
