using System.Text.Json;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Hooks;

// Something that happened to a record somebody watches: one per watcher and entity of an event.
public sealed record WatchMatch(string UserId, string NodeId, int Ordinal, string Kind, ChangeOp Op, string Fields, string? Rel, string? OtherId);

// Finds who is watching what an event changed. A record changed is matched by its id, and a link by both of its ends, so a
// person watching either one hears of it.
public static class WatchMatcher
{
    public static async Task<IReadOnlyList<WatchMatch>> MatchAsync(LinkbaseDbContext db, ChangeNotice notice, CancellationToken cancellationToken)
    {
        var candidates = Candidates(notice);
        if (candidates.Count == 0)
        {
            return [];
        }

        var ids = candidates.Select(c => c.NodeId).Distinct().ToArray();
        var watches = await db.Watches.AsNoTracking().Where(w => ids.Contains(w.NodeId)).Select(w => new { w.UserId, w.NodeId }).ToListAsync(cancellationToken);
        return candidates
            .Join(watches, c => c.NodeId, w => w.NodeId, (c, w) => new WatchMatch(w.UserId, c.NodeId, c.Ordinal, c.Kind, c.Op, c.Fields, c.Rel, c.OtherId))
            .ToList();
    }

    private sealed record Candidate(string NodeId, int Ordinal, string Kind, ChangeOp Op, string Fields, string? Rel, string? OtherId);

    // The entities an event lists. Only records and links can be watched, so definitions, labels and the rest are skipped.
    private static List<Candidate> Candidates(ChangeNotice notice)
    {
        var found = new List<Candidate>();
        using var document = JsonDocument.Parse(notice.Entities);
        var ordinal = 0;
        foreach (var entity in document.RootElement.EnumerateArray())
        {
            var at = ordinal;
            ordinal += 2;
            if (Text(entity, "op") is not { } opText || !SnakeCaseEnumConverter<ChangeOp>.TryFromStore(opText, out var op))
            {
                continue;
            }

            switch (Text(entity, "kind"))
            {
                case "node" when Text(entity, "id") is { } id:
                    var fields = entity.TryGetProperty("fields", out var list) && list.ValueKind == JsonValueKind.Array
                        ? string.Join(',', list.EnumerateArray().Select(f => f.GetString()).Where(f => !string.IsNullOrEmpty(f)))
                        : "";
                    found.Add(new Candidate(id, at, "node", op, fields, null, null));
                    break;
                case "link" when Text(entity, "source") is { } source && Text(entity, "target") is { } target:
                    found.Add(new Candidate(source, at, "link", op, "", Text(entity, "rel"), target));
                    found.Add(new Candidate(target, at + 1, "link", op, "", Text(entity, "rel"), source));
                    break;
            }
        }

        return found;
    }

    private static string? Text(JsonElement entity, string name) =>
        entity.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

// Opens a model's database as its owner, which is how the dispatcher reads: a hook hears of every change, so a watch hook
// writes for every watcher, and the notifications are filtered when the person reads them (see WatchRepository).
public static class ModelContexts
{
    public static Func<string, LinkbaseDbContext> Open(ModelCatalog catalog) =>
        key => new LinkbaseDbContext(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(catalog.ConnectionString(catalog.Find(key)!)).Options);
}

// The in-app half of watching a record (INT-5): writes a notification for each person watching something an event changed.
// A repeated delivery adds nothing, because each notification is unique by watcher, record, event and place in the event.
public sealed class WatchChangeHook(Func<string, LinkbaseDbContext> open) : IChangeHook
{
    // Reserved: the app runs this hook itself, so a configured hook can't use the key.
    public const string Key = "watch";

    public async Task HandleAsync(IReadOnlyList<ChangeNotice> notices, CancellationToken cancellationToken)
    {
        foreach (var group in notices.GroupBy(n => n.Model))
        {
            await using var db = open(group.Key);
            foreach (var notice in group)
            {
                foreach (var match in await WatchMatcher.MatchAsync(db, notice, cancellationToken))
                {
                    var op = SnakeCaseEnumConverter<ChangeOp>.ToStore(match.Op);
                    await db.Database.ExecuteSqlAsync(
                        $"""
                        INSERT INTO watch_notification (user_id, node_id, change_event_id, ordinal, kind, op, fields, rel, other_id, created_at)
                        VALUES ({match.UserId}, {match.NodeId}, {notice.Id}, {match.Ordinal}, {match.Kind}, {op}, {match.Fields}, {match.Rel}, {match.OtherId}, {notice.CreatedAt})
                        ON CONFLICT (user_id, node_id, change_event_id, ordinal) DO NOTHING
                        """,
                        cancellationToken);
                }
            }
        }
    }
}

// The skeleton for delivering a watch somewhere else: the same matching, then one line on standard output saying who is to be told
// and why. Replace the line with a call to mail, chat or a webhook, and add the kind to ChangeHookKinds.All. It writes no
// notifications, so it can run beside the in-app hook.
//
//   "Hooks": { "tell-people": { "Kind": "watch-console", "Models": ["consultancy"] } }
public sealed class WatchConsoleHookKind : ChangeHookKind
{
    public override string Id => "watch-console";

    public override IChangeHook Create(string key, IConfigurationSection settings, IServiceProvider services) =>
        new WatchConsoleHook(key, ModelContexts.Open(services.GetRequiredService<ModelCatalog>()), Console.Out);
}

public sealed class WatchConsoleHook(string key, Func<string, LinkbaseDbContext> open, TextWriter output) : IChangeHook
{
    public async Task HandleAsync(IReadOnlyList<ChangeNotice> notices, CancellationToken cancellationToken)
    {
        foreach (var group in notices.GroupBy(n => n.Model))
        {
            await using var db = open(group.Key);
            foreach (var notice in group)
            {
                foreach (var match in await WatchMatcher.MatchAsync(db, notice, cancellationToken))
                {
                    await output.WriteLineAsync(Line(key, group.Key, notice, match).AsMemory(), cancellationToken);
                }
            }
        }

        await output.FlushAsync(cancellationToken);
    }

    // Ids and field keys only, as in the event itself.
    public static string Line(string hook, string model, ChangeNotice notice, WatchMatch match) =>
        $"[{hook}] notify {match.UserId} about {match.NodeId} in {model}: {SnakeCaseEnumConverter<ChangeOp>.ToStore(match.Op)} {match.Kind}"
        + (match.Fields.Length > 0 ? $" ({match.Fields})" : "")
        + (match.Rel is not null ? $" {match.Rel} {match.OtherId}" : "")
        + $" [event {notice.Id}]";
}
