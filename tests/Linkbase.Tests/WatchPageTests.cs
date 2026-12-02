using Bunit;
using Linkbase.Core;
using Linkbase.Core.Records;
using Linkbase.Core.Watching;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// The Watch button on a record and the notifications page (INT-5). Who is told what is tried in WatchTests.
[Trait("Category", "Database")]
public sealed class WatchPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<IRecordRepository>(p => p.GetRequiredService<RecordRepository>());
        Services.AddSingleton<ExternalRefRepository>();
        Services.AddSingleton<Linkbase.Core.History.HistoryRepository>();
        Services.AddSingleton<Linkbase.Core.Security.LabelRepository>();
        return factory;
    }

    private static async Task NotifyAsync(ModelFactory factory, string user, string nodeId, long eventId)
    {
        await using var db = factory.CreateDbContext();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO watch_notification (user_id, node_id, change_event_id, ordinal, kind, op, fields) VALUES ({user}, {nodeId}, {eventId}, 0, 'node', 'update', 'title,name')");
    }

    [Fact]
    public async Task A_record_can_be_watched_and_unwatched_from_its_page()
    {
        var factory = await ConsultancyAsync();
        var watches = Services.BuildServiceProvider().GetRequiredService<WatchRepository>();
        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Project").Add(x => x.Key, "pr2"));

        Press(cut, "Watch");
        Told("Watching");
        Assert.True(await watches.IsWatchingAsync("project:pr2"));
        Sees(cut, "Unwatch");

        Press(cut, "Unwatch");
        Told("stopped watching");
        Assert.False(await watches.IsWatchingAsync("project:pr2"));
        Assert.NotNull(factory);
    }

    [Fact]
    public async Task Nobody_signed_in_is_not_offered_a_watch()
    {
        await ConsultancyAsync();
        TestUser.Id = null;

        var cut = RenderPage<RecordPage>(p => p.Add(x => x.Type, "Project").Add(x => x.Key, "pr2"));

        Sees(cut, "Edit");
        Assert.DoesNotContain("watch-toggle", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_notifications_page_lists_what_changed_and_marks_it_read()
    {
        var factory = await ConsultancyAsync();
        var watches = Services.BuildServiceProvider().GetRequiredService<WatchRepository>();
        await watches.WatchAsync("project:pr2");
        await NotifyAsync(factory, "test.user", "project:pr2", 1);
        await NotifyAsync(factory, "someone.else", "project:pr2", 1);

        var cut = RenderPage<NotificationsPage>();

        Sees(cut, "Changed title, name");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tr.notification-unread")));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-watched]")));

        Press(cut, "Mark all read (m)");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tr.notification-read")));
        Assert.Equal(0, await watches.UnreadCountAsync());

        Press(cut, "Unwatch");
        Told("stopped watching");
        Sees(cut, "You aren't watching anything");
    }

    [Fact]
    public async Task The_unread_count_is_only_the_signed_in_persons()
    {
        var factory = await ConsultancyAsync();
        await NotifyAsync(factory, "test.user", "project:pr2", 1);
        await NotifyAsync(factory, "someone.else", "project:pr2", 1);
        await NotifyAsync(factory, "someone.else", "project:pr2", 2);
        var badge = Services.BuildServiceProvider().GetRequiredService<WatchBadge>();

        await badge.RefreshAsync();

        Assert.Equal(1, badge.Unread);
    }
}
