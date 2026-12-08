using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Linkbase.Core.History;
using Linkbase.Core.Records;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Refresh;

// Asks sources for the values of refreshed fields and writes the answers (INT-7). One pass, for every model: sync each definition's
// rows, claim what is due while the definition's window is open, ask, and write the answers with the audit trail in one transaction
// per batch. See docs/refresh-sources.md and docs/operations.md.
//
// Nothing is held open across a call to a source: the rows are claimed and committed with a short lease first, so another instance
// leaves them alone and a crashed one's rows come due again when the lease runs out.
public sealed class PropertyRefreshRunner(
    Func<IReadOnlyList<string>> modelKeys, Func<string, LinkbaseDbContext> open, RefreshSources sources,
    IEnumerable<IRefreshSourceKind> kinds, TimeProvider time, ILogger logger)
{
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    // How often the rows are matched against the records again, so new and removed records are noticed.
    public static readonly TimeSpan ResyncEvery = TimeSpan.FromMinutes(5);

    // Failures of one kind in a row, over this many records, before the definition is stopped.
    public const int BlockAfter = 20;

    // Rows claimed at a time: at least BatchSize, and BatchPerCall for each call allowed at once.
    public const int BatchSize = 25;
    public const int BatchPerCall = 4;
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromDays(1);

    // Concurrent, because Refresh now runs alongside the scheduled pass.
    private readonly ConcurrentDictionary<(string Model, string Type, string Field), DateTimeOffset> _synced = new();
    private readonly Dictionary<string, DateTimeOffset> _nextCall = [];
    private readonly ConcurrentDictionary<string, DateTimeOffset> _warned = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _slots = new();
    private readonly ConcurrentDictionary<(string Model, string Type, string Field), SemaphoreSlim> _turns = new();
    private readonly object _gate = new();

    // How many sources were asked, across all models.
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var asked = 0;
        foreach (var model in modelKeys())
        {
            try
            {
                asked += await RunModelAsync(model, null, false, int.MaxValue, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A model not yet migrated has no refresh tables; it is tried again next pass, and says why.
                Warn($"model:{model}", e, "Refresh couldn't run on model {Model}.", model);
            }
        }

        return asked;
    }

    // One pass over one model: only `field` when given, and only the record `only` when given. `ignoreWindow`, `limit` and `only`
    // are for a person's own request (refresh run, Refresh now).
    public async Task<int> RunModelAsync(string model, string? field, bool ignoreWindow, int limit, CancellationToken cancellationToken, string? only = null)
    {
        await using var db = open(model);
        var now = time.GetUtcNow();
        var definitions = await DefinitionsAsync(db, cancellationToken);
        var asked = 0;
        foreach (var definition in definitions.Where(d => field is null || d.Field.Key == field))
        {
            var refresh = definition.Refresh;
            var source = sources.Find(refresh.Source);
            var kind = kinds.FirstOrDefault(k => k.Id == source?.Options.Kind);
            var problems = sources.Problems(refresh, kinds);
            if (source is null || kind is null || problems.Count > 0)
            {
                Warn($"{model}/{definition.Field.Key}", null, "Refresh of {Type}.{Field} on {Model} can't run: {Why}", definition.Type, definition.Field.Key, model,
                    string.Join(" ", problems));
                continue;
            }

            foreach (var warning in sources.Warnings(refresh, definition.Field.Type, definition.Field.Options))
            {
                Warn($"{model}/{definition.Field.Key}/{warning}", null, "Refresh of {Type}.{Field} on {Model}: {Warning}", definition.Type, definition.Field.Key, model, warning);
            }

            // One run at a time for a field in this instance. A person's request takes records whether due or not, so alongside a
            // scheduled pass it could ask about the same one twice. A scheduled pass leaves a busy field to whoever has it; a
            // person's request waits its turn.
            var turn = _turns.GetOrAdd((model, definition.Type, definition.Field.Key), _ => new SemaphoreSlim(1));
            if (!await turn.WaitAsync(ignoreWindow ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, cancellationToken))
            {
                continue;
            }

            try
            {
                await SyncAsync(db, model, definition, now, cancellationToken);
                if (!ignoreWindow && !RefreshSlots.IsOpen(now, refresh.ToWindow(), time.LocalTimeZone))
                {
                    continue;
                }

                // A scheduled pass asks as many as the source's rate allows in the time until the next one, so a backlog drains at
                // that rate and one field can't hold up the rest for long. A person's own request asks every record.
                var budget = ignoreWindow
                    ? limit - asked
                    : (int)Math.Min(limit - asked, Math.Max(1, Math.Ceiling(source.Options.PerSecond * PropertyRefreshService.Interval.TotalSeconds)));
                var batch = Math.Max(BatchSize, source.Options.Concurrency * BatchPerCall);
                while (budget > 0 && !cancellationToken.IsCancellationRequested)
                {
                    var size = Math.Min(batch, budget);
                    var claimed = await ClaimAsync(db, definition, size, LeaseFor(size, source), time.GetUtcNow(), ignoreWindow ? now : null, only, cancellationToken);
                    if (claimed.Count == 0)
                    {
                        break;
                    }

                    budget -= claimed.Count;
                    asked += claimed.Count;
                    await AskAndWriteAsync(db, definition, source, kind, claimed, cancellationToken);
                }
            }
            finally
            {
                turn.Release();
            }
        }

        return asked;
    }

    internal sealed record Definition(string Type, FieldDefinition Field, ModelRefresh Refresh);

    private static async Task<List<Definition>> DefinitionsAsync(LinkbaseDbContext db, CancellationToken cancellationToken)
    {
        var fields = await db.FieldDefinitions.AsNoTracking().Where(f => f.Refresh != null).OrderBy(f => f.NodeTypeName).ThenBy(f => f.Key).ToListAsync(cancellationToken);
        return fields.Select(f => (Field: f, Refresh: ModelRefresh.FromJson(f.Refresh)))
            .Where(f => f.Refresh is not null)
            .Select(f => new Definition(f.Field.NodeTypeName, f.Field, f.Refresh!)).ToList();
    }

    // Makes the rows match the records: one for each record the definition selects, none for any other. A changed definition moves
    // every row to its next slot under it (never to now, so a correction can't flood the source), and clears a block.
    private async Task SyncAsync(LinkbaseDbContext db, string model, Definition definition, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var key = (model, definition.Type, definition.Field.Key);
        var hash = definition.Refresh.Hash(sources.Fingerprint(definition.Refresh));
        var state = await db.RefreshDefinitionStates.SingleOrDefaultAsync(s => s.NodeTypeName == definition.Type && s.FieldKey == definition.Field.Key, cancellationToken);
        var changed = state is null || state.Hash != hash;
        if (!changed && _synced.TryGetValue(key, out var last) && now - last < ResyncEvery)
        {
            return;
        }

        var refresh = definition.Refresh;
        var window = refresh.ToWindow();
        var every = refresh.EveryTime ?? TimeSpan.FromDays(1); // a loaded definition always has one; the default is only for the type checker
        var zone = time.LocalTimeZone;
        var fieldKey = definition.Field.Key;
        var type = definition.Type;
        var matching = (refresh.Select is { } chosen
            ? await db.Database.SqlQuery<string>($"SELECT id AS \"Value\" FROM node WHERE type = {type} AND props ->> {chosen.Field} = {chosen.Value}").ToListAsync(cancellationToken)
            : await db.Database.SqlQuery<string>($"SELECT id AS \"Value\" FROM node WHERE type = {type}").ToListAsync(cancellationToken)).ToHashSet();

        // Rows for the field's records of this type, and for records that have gone.
        var existing = await db.RefreshStates.AsNoTracking()
            .Where(s => s.FieldKey == fieldKey && db.Nodes.Any(n => n.Id == s.NodeId && n.Type == type))
            .Select(s => s.NodeId).ToListAsync(cancellationToken);
        var have = existing.ToHashSet();
        foreach (var chunk in matching.Where(id => !have.Contains(id)).Chunk(1000))
        {
            db.RefreshStates.AddRange(chunk.Select(id => new RefreshState
            {
                NodeId = id,
                FieldKey = fieldKey,
                NextDueAt = RefreshSlots.Next(now, RefreshSlots.Fraction(id, fieldKey), every, window, zone),
                Status = RefreshStatus.Pending,
            }));
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }

        foreach (var chunk in existing.Where(id => !matching.Contains(id)).Chunk(1000))
        {
            await db.RefreshStates.Where(s => s.FieldKey == fieldKey && chunk.Contains(s.NodeId)).ExecuteDeleteAsync(cancellationToken);
        }

        if (changed)
        {
            foreach (var chunk in matching.Chunk(1000))
            {
                var rows = await db.RefreshStates.Where(s => s.FieldKey == fieldKey && chunk.Contains(s.NodeId)).ToListAsync(cancellationToken);
                foreach (var row in rows)
                {
                    row.NextDueAt = RefreshSlots.Next(now, RefreshSlots.Fraction(row.NodeId, fieldKey), every, window, zone);
                    row.Status = RefreshStatus.Pending;
                    row.Failures = 0;
                    row.Detail = null;
                }

                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
            }

            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO refresh_definition_state (node_type_name, field_key, hash, applied_at) VALUES ({type}, {fieldKey}, {hash}, {now})
                ON CONFLICT (node_type_name, field_key) DO UPDATE SET hash = EXCLUDED.hash, applied_at = EXCLUDED.applied_at
                """, cancellationToken);
        }

        // Rows whose record has gone, whatever the field.
        await db.Database.ExecuteSqlAsync($"DELETE FROM refresh_state rs WHERE NOT EXISTS (SELECT 1 FROM node n WHERE n.id = rs.node_id)", cancellationToken);
        _synced[key] = now;

        var source = sources.Find(refresh.Source);
        if (source is not null && RefreshCapacity.Check(matching.Count, refresh, source.Options.PerSecond) is { } warning)
        {
            logger.LogWarning("Refresh of {Type}.{Field} on {Model}: {Warning}", type, fieldKey, model, warning);
        }
    }

    internal sealed class Claimed
    {
        public string NodeId { get; set; } = "";
        public int Failures { get; set; }
    }

    // Takes the rows that are due and pushes their time out by the lease, in one short transaction. SKIP LOCKED means another
    // instance claiming at the same moment gets different rows. A person's own request (askedBefore set) takes rows whether due or
    // not, but only those not checked since the request began, so each is asked once and the loop ends.
    private static async Task<List<Claimed>> ClaimAsync(LinkbaseDbContext db, Definition definition, int limit, TimeSpan held, DateTimeOffset now, DateTimeOffset? askedBefore, string? only, CancellationToken cancellationToken)
    {
        var all = askedBefore is not null;
        var since = askedBefore ?? now;
        var type = definition.Type;
        var fieldKey = definition.Field.Key;
        var lease = now + held;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var rows = await db.Database.SqlQuery<Claimed>(
            $"""
            WITH due AS (
                SELECT rs.node_id, rs.field_key FROM refresh_state rs JOIN node n ON n.id = rs.node_id
                WHERE rs.field_key = {fieldKey} AND n.type = {type} AND ({all} OR rs.next_due_at <= {now}) AND (NOT {all} OR rs.last_checked_at IS NULL OR rs.last_checked_at < {since}) AND rs.status <> 'blocked' AND ({only}::text IS NULL OR rs.node_id = {only})
                ORDER BY rs.next_due_at LIMIT {limit} FOR UPDATE OF rs SKIP LOCKED)
            UPDATE refresh_state s SET next_due_at = {lease} FROM due WHERE s.node_id = due.node_id AND s.field_key = due.field_key
            RETURNING s.node_id AS "NodeId", s.failures AS "Failures"
            """).ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return rows;
    }

    private sealed record Outcome(string NodeId, int Failures, RefreshAnswer Answer);

    private async Task AskAndWriteAsync(
        LinkbaseDbContext db, Definition definition, RefreshSource source, IRefreshSourceKind kind, List<Claimed> claimed, CancellationToken cancellationToken)
    {
        var ids = claimed.Select(c => c.NodeId).ToList();
        var nodes = await db.Nodes.AsNoTracking().Where(n => ids.Contains(n.Id)).Select(n => new { n.Id, n.Key, n.Name, n.Props }).ToDictionaryAsync(n => n.Id, cancellationToken);
        // Calls overlap up to the source's Concurrency, shared by every run in this instance. Only the calls: the context is
        // used before and after them. A replay reads a file, so it stays one at a time.
        var slots = _slots.GetOrAdd(source.Name, _ => new SemaphoreSlim(source.IsReplay ? 1 : source.Options.Concurrency));
        var outcomes = await Task.WhenAll(claimed.Where(row => nodes.ContainsKey(row.NodeId)).Select(async row =>
        {
            var node = nodes[row.NodeId];
            await slots.WaitAsync(cancellationToken);
            try
            {
                if (!source.IsReplay)
                {
                    await PaceAsync(source, cancellationToken);
                }

                return new Outcome(row.NodeId, row.Failures, await AskAsync(kind, definition, source, node.Id, node.Key, node.Name, node.Props, cancellationToken));
            }
            finally
            {
                slots.Release();
            }
        }));

        await WriteAsync(db, definition, source, [.. outcomes], cancellationToken);
    }

    // Long enough for a batch to be paced out and for every call in it to time out, so no other run takes its rows meanwhile.
    private static TimeSpan LeaseFor(int size, RefreshSource source) =>
        Lease + TimeSpan.FromSeconds(size / Math.Max(source.Options.PerSecond, 0.01)) + (HttpTransport.Timeout * Math.Ceiling(size / (double)source.Options.Concurrency));

    // One record's answer. A source kind that throws is a transient failure, not the end of the pass.
    internal static async Task<RefreshAnswer> AskAsync(
        IRefreshSourceKind kind, Definition definition, RefreshSource source, string id, string key, string name, string props, CancellationToken cancellationToken)
    {
        try
        {
            var request = new RefreshRequest(definition.Field, definition.Refresh, source, id, key, name, RecordRepository.Values(props));
            return await kind.FetchAsync(request, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new RefreshAnswer(RefreshAnswerKind.Transient, null, $"the source kind failed: {e.GetType().Name}", null);
        }
    }

    // Keeps calls to one source to its PerSecond within this instance.
    private async Task PaceAsync(RefreshSource source, CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            var at = _nextCall.TryGetValue(source.Name, out var next) && next > now ? next : now;
            _nextCall[source.Name] = at + TimeSpan.FromSeconds(1 / Math.Max(source.Options.PerSecond, 0.01));
            wait = at - now;
        }

        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, time, cancellationToken);
        }
    }

    // The answers written in one transaction: the values that changed, the audit trail for them, and every row's next time.
    private async Task WriteAsync(
        LinkbaseDbContext db, Definition definition, RefreshSource source, List<Outcome> outcomes, CancellationToken cancellationToken)
    {
        if (outcomes.Count == 0)
        {
            return;
        }

        var refresh = definition.Refresh;
        var fieldKey = definition.Field.Key;
        var window = refresh.ToWindow();
        var zone = time.LocalTimeZone;
        var now = time.GetUtcNow();
        var ids = outcomes.Select(o => o.NodeId).ToList();
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var settings = await ChangeRecorder.SettingsAsync(db, cancellationToken);
        var states = await db.RefreshStates.Where(s => s.FieldKey == fieldKey && ids.Contains(s.NodeId)).ToDictionaryAsync(s => s.NodeId, cancellationToken);
        var nodes = await db.Nodes.Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, cancellationToken);
        var changes = new List<PendingChange>();
        foreach (var outcome in outcomes)
        {
            if (!states.TryGetValue(outcome.NodeId, out var state) || !nodes.TryGetValue(outcome.NodeId, out var node))
            {
                continue;
            }

            var answer = outcome.Answer;
            var slot = RefreshSlots.Next(now, RefreshSlots.Fraction(outcome.NodeId, fieldKey), refresh.EveryTime ?? TimeSpan.FromDays(1), window, zone);
            state.LastCheckedAt = now;
            state.SourceUrl = answer.SourceUrl ?? state.SourceUrl;
            switch (answer.Kind)
            {
                case RefreshAnswerKind.Value:
                    state.Status = RefreshStatus.Ok;
                    state.Detail = null;
                    state.Failures = 0;
                    state.NextDueAt = slot;
                    var props = JsonNode.Parse(node.Props) as JsonObject ?? [];
                    var before = RecordRepository.Values(node.Props);
                    props[fieldKey] = answer.Value!.DeepClone();
                    var afterProps = props.ToJsonString();
                    var after = RecordRepository.Values(afterProps);
                    if (before.GetValueOrDefault(fieldKey) != after.GetValueOrDefault(fieldKey))
                    {
                        node.Props = afterProps;
                        state.LastChangedAt = now;
                        changes.AddRange(ChangeRecorder.NodeUpdated(node.Id, node.Name, before, node.Name, after));
                    }

                    break;
                case RefreshAnswerKind.Skipped:
                    state.Status = RefreshStatus.Skipped;
                    state.Detail = answer.Detail;
                    state.Failures = 0;
                    state.NextDueAt = slot;
                    break;
                case RefreshAnswerKind.Transient:
                    state.Status = RefreshStatus.Failed;
                    state.Detail = answer.Detail;
                    state.Failures = outcome.Failures + 1;
                    var wait = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, (long)((refresh.EveryTime ?? TimeSpan.FromDays(1)).Ticks * Math.Pow(2, Math.Min(state.Failures, 20)))));
                    if (answer.RetryAfter is { } retry && retry > wait)
                    {
                        wait = retry > MaxBackoff ? MaxBackoff : retry;
                    }

                    state.NextDueAt = RefreshSlots.NextOpen(now + wait, window, zone);
                    break;
                default:
                    state.Status = RefreshStatus.Failed;
                    state.Failures = state.Detail == answer.Detail ? Math.Max(outcome.Failures, state.Failures) + 1 : 1;
                    state.Detail = answer.Detail;
                    state.NextDueAt = slot;
                    break;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        var origin = source.IsReplay ? $"replay:{source.Name}" : source.Options.BaseUrl;
        await ChangeRecorder.WriteAsync(db, settings, JustificationKind.Refresh,
            new ChangeReason($"Refreshed {fieldKey} from {source.Name}", SourceId: origin), changes, cancellationToken: cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await BlockIfBrokenAsync(db, definition, outcomes, now, cancellationToken);
    }

    // When 20 records in a row fail the same way and none succeeded, the definition is wrong, so stop spending the source's quota
    // on it. A changed definition clears it (see SyncAsync), as does refresh run after a fix.
    private static async Task BlockIfBrokenAsync(LinkbaseDbContext db, Definition definition, List<Outcome> outcomes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (outcomes.Any(o => o.Answer.Kind == RefreshAnswerKind.Value))
        {
            return;
        }

        var type = definition.Type;
        var fieldKey = definition.Field.Key;
        foreach (var detail in outcomes.Where(o => o.Answer.Kind == RefreshAnswerKind.Permanent).Select(o => o.Answer.Detail).Distinct())
        {
            var count = await db.RefreshStates.CountAsync(s => s.FieldKey == fieldKey && s.Status == RefreshStatus.Failed && s.Detail == detail, cancellationToken);
            if (count < BlockAfter)
            {
                continue;
            }

            var blocked = $"stopped after {count} records in a row failed the same way: {detail}";
            var far = now.AddYears(100);
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE refresh_state rs SET status = 'blocked', detail = {blocked}, next_due_at = {far}
                FROM node n WHERE n.id = rs.node_id AND n.type = {type} AND rs.field_key = {fieldKey} AND rs.status <> 'blocked'
                """, cancellationToken);
            return;
        }
    }

    private void Warn(string key, Exception? exception, string message, params object[] args)
    {
        var now = time.GetUtcNow();
        if (_warned.TryGetValue(key, out var last) && now - last < TimeSpan.FromHours(1))
        {
            return;
        }

        _warned[key] = now;
        if (exception is null)
        {
            logger.LogWarning(message, args);
        }
        else
        {
            logger.LogWarning(exception, message, args);
        }
    }
}

// Whether a window and a source's rate can keep up with the records, worked out from the figures alone.
public static class RefreshCapacity
{
    // Calls a second the definition asks for: each record once in `every`, and inside the window when there is one.
    public static double Wanted(int records, ModelRefresh refresh)
    {
        var window = refresh.ToWindow();
        var every = refresh.EveryTime ?? TimeSpan.FromDays(1);
        var seconds = window is null
            ? every.TotalSeconds
            : Math.Max(1, every.TotalDays) * RefreshSlots.Length(window).TotalSeconds;
        return records / Math.Max(seconds, 1);
    }

    // A sentence when the rate wanted is more than the source allows, else null.
    public static string? Check(int records, ModelRefresh refresh, double perSecond)
    {
        var wanted = Wanted(records, refresh);
        return wanted > perSecond
            ? $"too small: {records} records want {wanted:0.##} calls a second, and the source allows {perSecond:0.##}. Widen the window, lengthen every, or raise PerSecond."
            : null;
    }
}
