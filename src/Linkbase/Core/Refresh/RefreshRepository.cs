using Linkbase.Core.Models;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Refresh;

// One refreshed field as the Refresh page and the refresh command show it (INT-7).
public sealed record RefreshDefinitionInfo(
    string Type, string Field, string Every, string? Window, string Source, bool SourceReady, int Records,
    int Ok, int Skipped, int Failed, int Blocked, int Pending, int Due, DateTimeOffset? OldestCheck, DateTimeOffset? NextDue, IReadOnlyList<string> Warnings);

// How one record's refreshed field stands, for the record page.
public sealed record RefreshRecordInfo(string FieldKey, RefreshStatus Status, DateTimeOffset? LastCheckedAt, DateTimeOffset? LastChangedAt, string? Detail, int Failures, string? Host);

// Reads what the refresh runner has recorded, and asks it for a check now. Reads go through DTOs; the writes are the runner's.
// Two separate things are checked. The Refresh page and its button are for administrators (AdminAccess), which says what a person
// may do. What they may see is still theirs alone: the counts cover only records row security shows them, and a field masked from
// them is left out. The button asks about every record, because the schedule would anyway.
public sealed class RefreshRepository(
    IDbContextFactory<LinkbaseDbContext> contextFactory, CurrentModel model, RefreshCoordinator coordinator, RefreshSources sources, TimeProvider time,
    FieldPolicy fieldPolicy, AdminAccess? admin = null)
{
    private ValueTask RequireAdminAsync(CancellationToken cancellationToken) => admin?.RequireAsync(cancellationToken) ?? ValueTask.CompletedTask;

    public async Task<IReadOnlyList<RefreshDefinitionInfo>> DefinitionsAsync(CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await ReadDefinitionsAsync(db, await fieldPolicy.HiddenAsync(db, cancellationToken), cancellationToken);
    }

    // The same for any model's database, which the refresh command uses. No one is signed in there, so nobody is checked and
    // everything is counted.
    public Task<IReadOnlyList<RefreshDefinitionInfo>> DefinitionsAsync(LinkbaseDbContext db, CancellationToken cancellationToken = default) =>
        ReadDefinitionsAsync(db, HiddenFields.None, cancellationToken);

    private async Task<IReadOnlyList<RefreshDefinitionInfo>> ReadDefinitionsAsync(LinkbaseDbContext db, HiddenFields hidden, CancellationToken cancellationToken)
    {
        var fields = await db.FieldDefinitions.AsNoTracking().Where(f => f.Refresh != null).OrderBy(f => f.NodeTypeName).ThenBy(f => f.Key)
            .Select(f => new { f.NodeTypeName, f.Key, f.Refresh, f.Type, f.Options }).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var result = new List<RefreshDefinitionInfo>();
        foreach (var field in fields)
        {
            var refresh = ModelRefresh.FromJson(field.Refresh);
            if (refresh is null || hidden.IsHidden(field.NodeTypeName, field.Key))
            {
                continue;
            }

            // The type's rows of this field. refresh_state has no policy of its own; the join to node is what applies the viewer's.
            var states = db.RefreshStates.AsNoTracking()
                .Where(s => s.FieldKey == field.Key && db.Nodes.Any(n => n.Id == s.NodeId && n.Type == field.NodeTypeName));
            if (hidden.HasOverrides)
            {
                // Records whose own label hides this field from the viewer.
                var labelled = await db.NodePropertyLabels.AsNoTracking()
                    .Where(l => l.Key == field.Key && states.Any(s => s.NodeId == l.NodeId))
                    .Select(l => l.NodeId).ToListAsync(cancellationToken);
                var forThese = await hidden.ForRecordsAsync(db, labelled, cancellationToken);
                var masked = labelled.Where(id => forThese.IsHidden(field.NodeTypeName, id, field.Key)).ToList();
                states = states.Where(s => !masked.Contains(s.NodeId));
            }

            var count = await states.GroupBy(s => s.FieldKey)
                .Select(g => new
                {
                    Total = g.Count(),
                    Ok = g.Count(s => s.Status == RefreshStatus.Ok),
                    Skipped = g.Count(s => s.Status == RefreshStatus.Skipped),
                    Failed = g.Count(s => s.Status == RefreshStatus.Failed),
                    Blocked = g.Count(s => s.Status == RefreshStatus.Blocked),
                    Pending = g.Count(s => s.Status == RefreshStatus.Pending),
                    Due = g.Count(s => s.NextDueAt <= now && s.Status != RefreshStatus.Blocked),
                    Oldest = g.Min(s => s.LastCheckedAt),
                    Next = g.Min(s => (DateTimeOffset?)s.NextDueAt),
                }).FirstOrDefaultAsync(cancellationToken);

            var source = sources.Find(refresh.Source);
            var problems = sources.Problems(refresh, coordinator.Kinds);
            var warnings = new List<string>(problems);
            warnings.AddRange(sources.Warnings(refresh, field.Type, field.Options));
            if (source is not null && RefreshCapacity.Check(count?.Total ?? 0, refresh, source.Options.PerSecond) is { } tooSmall)
            {
                warnings.Add(char.ToUpperInvariant(tooSmall[0]) + tooSmall[1..]);
            }

            if ((count?.Blocked ?? 0) > 0)
            {
                warnings.Add($"{count!.Blocked} records are blocked after repeated failures of the same kind. Correct the field's definition or the source's request to start them again.");
            }

            result.Add(new RefreshDefinitionInfo(
                field.NodeTypeName, field.Key, refresh.Every ?? "", refresh.ToWindow() is { } w ? $"{w.From.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}-{w.To.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}" : null, refresh.Source ?? "",
                problems.Count == 0,
                count?.Total ?? 0, count?.Ok ?? 0, count?.Skipped ?? 0, count?.Failed ?? 0, count?.Blocked ?? 0, count?.Pending ?? 0, count?.Due ?? 0,
                count?.Oldest, count?.Next, warnings));
        }

        return result;
    }

    // The state of each refreshed field of a record, keyed by field key.
    public async Task<IReadOnlyDictionary<string, RefreshRecordInfo>> ForRecordAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var type = await db.Nodes.AsNoTracking().Where(n => n.Id == nodeId).Select(n => n.Type).SingleOrDefaultAsync(cancellationToken);
        if (type is null)
        {
            return new Dictionary<string, RefreshRecordInfo>();
        }

        var hidden = await (await fieldPolicy.HiddenAsync(db, cancellationToken)).ForRecordsAsync(db, [nodeId], cancellationToken);
        var rows = await db.RefreshStates.AsNoTracking().Where(s => s.NodeId == nodeId)
            .Select(s => new { s.FieldKey, s.Status, s.LastCheckedAt, s.LastChangedAt, s.Detail, s.Failures, s.SourceUrl }).ToListAsync(cancellationToken);
        return rows.Where(r => !hidden.IsHidden(type, nodeId, r.FieldKey)).ToDictionary(r => r.FieldKey, r => new RefreshRecordInfo(
            r.FieldKey, r.Status, r.LastCheckedAt, r.LastChangedAt, r.Detail, r.Failures, SourceName(r.SourceUrl)));
    }

    // What a record page calls where a value came from: the host, never the whole address. A replayed answer has none.
    public static string? SourceName(string? sourceUrl) =>
        !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) ? null
        : uri.Scheme == "replay" ? "a replay file"
        : uri.Host.Length == 0 ? null : uri.Host;

    // Starts asking about every record of a field, ignoring its window, and returns without waiting: thousands of records can take
    // far longer than a page should wait. False when that field is already being asked for.
    public async Task<bool> RefreshNowAsync(string field, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        return coordinator.Start(model.Info.Key, field);
    }

    public bool IsRefreshing(string field) => coordinator.IsRunning(model.Info.Key, field);
}
