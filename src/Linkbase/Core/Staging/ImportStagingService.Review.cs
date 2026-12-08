using System.Text.Json;
using System.Text.Json.Nodes;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Linkbase.Core.Staging;

public sealed partial class ImportStagingService
{
    public async Task<StagedBatch?> GetAsync(long batchId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var batch = await (await ImportAccess.ReadableAsync(db, users, cancellationToken))
            .Where(b => b.Id == batchId && b.UserId == AppUser.DefaultId)
            .Select(b => new { b.Id, b.Source, b.RawPayload, b.Status, b.CreatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (batch is null)
        {
            return null;
        }

        var counts = await db.StagedItems.AsNoTracking()
            .Where(i => i.ImportBatchId == batchId)
            .GroupBy(i => i.Kind)
            .Select(g => new { Kind = g.Key, Total = g.Count(), Included = g.Count(i => i.Included) })
            .ToListAsync(cancellationToken);
        return Summarise(batch.Id, batch.Source, batch.RawPayload, batch.Status, batch.CreatedAt, counts.ToDictionary(c => c.Kind, c => (c.Total, c.Included)));
    }

    // What StageAsync marks a batch's summary with, which tells the imports that were staged from those a domain loaded itself,
    // such as climbing's logbook loads from the command line.
    private const string StagedPayload = """{"staged": true}""";

    // The latest imports that were staged, whether or not they've been committed since.
    public async Task<IReadOnlyList<StagedBatch>> RecentAsync(int count, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var batches = await (await ImportAccess.ReadableAsync(db, users, cancellationToken))
            .Where(b => EF.Functions.JsonContains(b.RawPayload!, StagedPayload) && b.UserId == AppUser.DefaultId)
            .OrderByDescending(b => b.Id)
            .Take(count)
            .Select(b => new { b.Id, b.Source, b.RawPayload, b.Status, b.CreatedAt })
            .ToListAsync(cancellationToken);
        var ids = batches.Where(b => b.Status == ImportStatus.Staged).Select(b => b.Id).ToList();
        var counts = ids.Count == 0
            ? []
            : await db.StagedItems.AsNoTracking()
                .Where(i => ids.Contains(i.ImportBatchId))
                .GroupBy(i => new { i.ImportBatchId, i.Kind })
                .Select(g => new { g.Key.ImportBatchId, g.Key.Kind, Total = g.Count(), Included = g.Count(i => i.Included) })
                .ToListAsync(cancellationToken);
        return batches.Select(b => Summarise(b.Id, b.Source, b.RawPayload, b.Status, b.CreatedAt,
            counts.Where(c => c.ImportBatchId == b.Id).ToDictionary(c => c.Kind, c => (c.Total, c.Included)))).ToList();
    }

    private StagedBatch Summarise(
        long id, string source, string? payload, ImportStatus status, DateTimeOffset at, Dictionary<StagedKind, (int Total, int Included)> counts)
    {
        var summary = JsonNode.Parse(payload ?? "{}") as JsonObject ?? [];
        var records = counts.GetValueOrDefault(StagedKind.Record);
        var links = counts.GetValueOrDefault(StagedKind.Link);
        var notes = (summary["notes"] as JsonArray)?.Select(n => (string?)n ?? "").ToList() ?? [];
        return new StagedBatch(id, source, (string?)summary["file"] ?? domains?.SourceName(source) ?? source, (string?)summary["what"] ?? "records", status, records.Total, links.Total,
            records.Included + links.Included, (int?)summary["alreadyThere"] ?? 0, (int?)summary["skipped"] ?? 0, notes, (int?)summary["added"] ?? 0, at)
        {
            Updating = (int?)summary["updating"] ?? 0,
            Label = LabelIn(summary),
        };
    }

    // A page of a batch's items for review: records in the order they were in the file, then links.
    public async Task<StagedPage> ReviewAsync(long batchId, StagedKind? kind, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        if (!await (await ImportAccess.ReadableAsync(db, users, cancellationToken)).AnyAsync(b => b.Id == batchId, cancellationToken))
        {
            return new StagedPage(0, []);
        }

        var query = db.StagedItems.AsNoTracking().Where(i => i.ImportBatchId == batchId);
        if (kind is { } only)
        {
            query = query.Where(i => i.Kind == only);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(i => i.Kind).ThenBy(i => i.Id).Skip(page * pageSize).Take(pageSize)
            .Select(i => new { i.Id, i.Kind, i.Type, i.Key, i.Name, i.Props, i.RelType, i.SourceId, i.TargetId, i.TargetType, i.Included })
            .ToListAsync(cancellationToken);
        // A link is shown by the names of its ends: those staged in this batch, or else those already in the model.
        var ends = items.Where(i => i.Kind == StagedKind.Link).SelectMany(i => new[] { i.SourceId, i.TargetId }).OfType<string>().Distinct().ToList();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ends.Count > 0)
        {
            foreach (var node in await db.Nodes.AsNoTracking().Where(n => ends.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToListAsync(cancellationToken))
            {
                names[node.Id] = node.Name;
            }

            var staged = await db.StagedItems.AsNoTracking().Where(i => i.ImportBatchId == batchId && i.Kind == StagedKind.Record && i.Key != null)
                .Select(i => new { i.Type, i.Key, i.Name }).ToListAsync(cancellationToken);
            foreach (var record in staged)
            {
                names.TryAdd($"{record.Type.ToLowerInvariant()}:{record.Key}", record.Name ?? record.Key!);
            }
        }

        // A record that is already there is shown by what it would change.
        var current = new Dictionary<string, (string Name, string Props)>(StringComparer.Ordinal);
        var records = items.Where(i => i.Kind == StagedKind.Record && i.SourceId != null).Select(i => i.SourceId!).ToList();
        if (records.Count > 0 && await UpdatesAsync(db, batchId, cancellationToken))
        {
            foreach (var node in await db.Nodes.AsNoTracking().Where(n => records.Contains(n.Id)).Select(n => new { n.Id, n.Name, n.Props }).ToListAsync(cancellationToken))
            {
                current[node.Id] = (node.Name, node.Props);
            }
        }

        var hidden = await HiddenAsync(db, current.Keys, cancellationToken);
        string End(string? id) => id is null ? "" : names.GetValueOrDefault(id, id);
        return new StagedPage(total, items.Select(i => i.Kind == StagedKind.Record
            ? i.SourceId is not null && current.TryGetValue(i.SourceId, out var there)
                ? new StagedRow(i.Id, i.Kind, i.Type, i.Name ?? i.Key ?? "", $"Update {i.Key}: {Changes(there.Name, Unmasked(hidden, i.Type, i.SourceId, there.Props), i.Name ?? "", Unmasked(hidden, i.Type, i.SourceId, i.Props))}", i.Included) { Updating = true }
                : new StagedRow(i.Id, i.Kind, i.Type, i.Name ?? i.Key ?? "", Detail(i.Key, i.Props), i.Included)
            : new StagedRow(i.Id, i.Kind, i.Type, $"{End(i.SourceId)} {i.RelType} {End(i.TargetId)}", LinkDetail(i.Type, i.RelType, i.TargetType, i.Props), i.Included) { TargetType = i.TargetType }).ToList());
    }

    private static async Task<bool> UpdatesAsync(LinkbaseDbContext db, long batchId, CancellationToken cancellationToken) =>
        JsonNode.Parse(await db.ImportBatches.AsNoTracking().Where(b => b.Id == batchId).Select(b => b.RawPayload).SingleOrDefaultAsync(cancellationToken) ?? "{}") is JsonObject summary
        && (bool?)summary["update"] == true;

    // What staged values would change on a record, such as "city: Bern → Zurich · rating: (empty) → 4". Values the import has
    // none for are left alone, so they aren't listed.
    private static string Changes(string name, string props, string stagedName, string? stagedProps)
    {
        var now = RecordRepository.Values(props);
        var parts = new List<string>();
        if (stagedName != name)
        {
            parts.Add($"name: {Shown(name)} → {Shown(stagedName)}");
        }

        foreach (var (key, value) in RecordRepository.Values(stagedProps ?? "{}"))
        {
            if (now.GetValueOrDefault(key) != value)
            {
                parts.Add($"{key}: {Shown(now.GetValueOrDefault(key))} → {Shown(value)}");
            }
        }

        return parts.Count == 0 ? "no change" : string.Join(" · ", parts);
    }

    private static string Shown(string? text) => string.IsNullOrEmpty(text) ? "(empty)" : text.Replace("\n", ",");

    // The kinds of record it links, then the link's values, such as "Person WORKS_ON Project · role: Lead".
    private static string LinkDetail(string sourceType, string? relType, string? targetType, string? props)
    {
        var values = JsonNode.Parse(props ?? "{}") as JsonObject ?? [];
        return string.Join(" · ", new[] { $"{sourceType} {relType} {targetType}" }.Concat(values.Select(v => $"{v.Key}: {Shown(v.Value)}")));
    }

    // The key, then each value, such as "s1 · city: Bern · rating: 4".
    private static string Detail(string? key, string? props)
    {
        var values = JsonNode.Parse(props ?? "{}") as JsonObject ?? [];
        return string.Join(" · ", new[] { key ?? "" }.Concat(values.Select(v => $"{v.Key}: {Shown(v.Value)}")));
    }

    private static string Shown(JsonNode? value) => value switch
    {
        JsonArray list => string.Join(", ", list.Select(Shown)),
        JsonValue text when text.TryGetValue<string>(out var s) => s,
        _ => value?.ToJsonString() ?? "",
    };

    // Items left out are not imported. Only a staged batch can change.
    public async Task SetIncludedAsync(long batchId, IReadOnlyCollection<long> itemIds, bool included, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureStagedAsync(db, batchId, cancellationToken);
        await db.StagedItems.Where(i => i.ImportBatchId == batchId && itemIds.Contains(i.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Included, included), cancellationToken);
    }

    // Every item of a kind, or of both when kind is null.
    public async Task SetAllIncludedAsync(long batchId, StagedKind? kind, bool included, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureStagedAsync(db, batchId, cancellationToken);
        await db.StagedItems.Where(i => i.ImportBatchId == batchId && (kind == null || i.Kind == kind))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Included, included), cancellationToken);
    }

    private async Task<ImportBatch> EnsureStagedAsync(LinkbaseDbContext db, long batchId, CancellationToken cancellationToken)
    {
        var batch = await (await ImportAccess.ReadableAsync(db, users, cancellationToken))
            .SingleOrDefaultAsync(b => b.Id == batchId && b.UserId == AppUser.DefaultId, cancellationToken)
            ?? throw new LinkbaseValidationException("There's no such import.");
        return batch.Status == ImportStatus.Staged ? batch : throw new LinkbaseValidationException("This import has already been committed or discarded.");
    }

    // Drops a staged import without adding anything.
    public async Task DiscardAsync(long batchId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureStagedAsync(db, batchId, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.StagedItems.Where(i => i.ImportBatchId == batchId).ExecuteDeleteAsync(cancellationToken);
        await db.ImportBatches.Where(b => b.Id == batchId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, ImportStatus.Undone).SetProperty(b => b.UpdatedAt, DateTimeOffset.UtcNow), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
