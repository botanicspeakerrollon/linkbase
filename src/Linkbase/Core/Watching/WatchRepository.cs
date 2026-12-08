using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Watching;

public sealed record WatchedRecord(string NodeId, string Type, string Key, string Name, DateTimeOffset WatchedAt);

// One thing that happened to something the person watches. Name and Type are null when the record is gone, in which case Deleted
// is true and only its id is known. OtherName is the other end of a link, and null when the person can't see it.
public sealed record WatchNotice(
    long Id, string NodeId, string? Type, string? Key, string? Name, string Kind, ChangeOp Op, IReadOnlyList<string> Fields,
    string? Rel, string? OtherName, DateTimeOffset CreatedAt, bool Read)
{
    public bool Deleted => Name is null;
}

// A person's watches and what has happened to them (INT-5). Everything is for the signed-in user, taken from ICurrentUserAccessor,
// and nothing here can name another. Reads go through the person's own connection, so a record they can't see (row security)
// drops out of the lists and the count. See docs/history/watch-notifications-plan.md.
public sealed class WatchRepository(IDbContextFactory<LinkbaseDbContext> contextFactory, ICurrentUserAccessor users, FieldPolicy fieldPolicy, TimeProvider time)
{
    public const int NoticeLimit = 200;

    private async ValueTask<string?> UserAsync(CancellationToken cancellationToken) => (await users.GetAsync(cancellationToken)).Id;

    // Whether the person can watch at all: someone not signed in has no id to keep a watch under.
    public async Task<bool> CanWatchAsync(CancellationToken cancellationToken = default) => await UserAsync(cancellationToken) is not null;

    public async Task WatchAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        var user = await UserAsync(cancellationToken) ?? throw new LinkbaseValidationException("Sign in to watch a record.");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        // Read on the person's connection, so a record they can't see can't be watched, and can't be told apart from one that isn't there.
        if (!await db.Nodes.AsNoTracking().AnyAsync(n => n.Id == nodeId, cancellationToken))
        {
            throw new LinkbaseValidationException("That record doesn't exist.");
        }

        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO watch (user_id, node_id, created_at) VALUES ({user}, {nodeId}, {now}) ON CONFLICT (user_id, node_id) DO NOTHING",
            cancellationToken);
    }

    public async Task UnwatchAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return;
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await db.Watches.Where(w => w.UserId == user && w.NodeId == nodeId).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<bool> IsWatchingAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return false;
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Watches.AsNoTracking().AnyAsync(w => w.UserId == user && w.NodeId == nodeId, cancellationToken);
    }

    // What the person watches that they can still see, newest first.
    public async Task<IReadOnlyList<WatchedRecord>> WatchesAsync(CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return [];
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await (
            from w in db.Watches.AsNoTracking()
            where w.UserId == user
            join n in db.Nodes.AsNoTracking() on w.NodeId equals n.Id
            orderby w.CreatedAt descending, w.Id descending
            select new WatchedRecord(n.Id, n.Type, n.Key, n.Name, w.CreatedAt)).ToListAsync(cancellationToken);
    }

    // The person's own notifications that they may see: those on records row security shows them, and a deleted record's own
    // deletion (which can't be checked, as it's gone, and was visible to them when they started watching).
    // A notification about a link needs the link itself to be visible too, with both its ends. A removed link can't be checked,
    // so with row security on it isn't told.
    private static async Task<IQueryable<WatchNotification>> VisibleAsync(LinkbaseDbContext db, string user, CancellationToken cancellationToken)
    {
        var mine = db.WatchNotifications.AsNoTracking().Where(n => n.UserId == user
            && (db.Nodes.Any(x => x.Id == n.NodeId) || (n.Kind == "node" && n.Op == ChangeOp.Delete)));
        return await RowSecurity.IsEnabledAsync(db, cancellationToken)
            ? mine.Where(n => n.Kind != "link" || db.NodeLinks.Any(l => l.RelType == n.Rel
                && ((l.SourceId == n.NodeId && l.TargetId == n.OtherId) || (l.SourceId == n.OtherId && l.TargetId == n.NodeId))))
            : mine;
    }

    public async Task<int> UnreadCountAsync(CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return 0;
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await (await VisibleAsync(db, user, cancellationToken)).CountAsync(n => n.ReadAt == null, cancellationToken);
    }

    public async Task<IReadOnlyList<WatchNotice>> NoticesAsync(bool unreadOnly = false, CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return [];
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var visible = await VisibleAsync(db, user, cancellationToken);
        var rows = await (
            from n in visible
            where !unreadOnly || n.ReadAt == null
            join node in db.Nodes.AsNoTracking() on n.NodeId equals node.Id into nodes
            from node in nodes.DefaultIfEmpty()
            join other in db.Nodes.AsNoTracking() on n.OtherId equals other.Id into others
            from other in others.DefaultIfEmpty()
            orderby n.Id descending
            select new { n.Id, n.NodeId, Type = node.Type, Key = node.Key, Name = node.Name, n.Kind, n.Op, n.Fields, n.Rel, OtherName = other.Name, n.CreatedAt, n.ReadAt })
            .Take(NoticeLimit).ToListAsync(cancellationToken);

        // The keys of fields this person may not see are left out, which is all a notification could say about them.
        var hidden = await (await fieldPolicy.HiddenAsync(db, cancellationToken)).ForRecordsAsync(db, rows.Select(r => r.NodeId), cancellationToken);
        return rows.Select(r => new WatchNotice(
            r.Id, r.NodeId, r.Type, r.Key, r.Name, r.Kind, r.Op,
            r.Fields.Length == 0 ? [] : r.Fields.Split(',').Where(f => r.Type is null || !hidden.IsHidden(r.Type, r.NodeId, f)).ToList(),
            r.Rel, r.OtherName, r.CreatedAt, r.ReadAt is not null)).ToList();
    }

    public async Task MarkReadAsync(long notificationId, CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return;
        }

        var now = time.GetUtcNow();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await db.WatchNotifications.Where(n => n.UserId == user && n.Id == notificationId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), cancellationToken);
    }

    public async Task MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        if (await UserAsync(cancellationToken) is not { } user)
        {
            return;
        }

        var now = time.GetUtcNow();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await db.WatchNotifications.Where(n => n.UserId == user && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), cancellationToken);
    }
}
