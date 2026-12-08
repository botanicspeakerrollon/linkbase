using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Linkbase.Core.History;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Linkbase.Core.Records;

// Replaces what a domain module derives. It is the module's own path in, so it runs no hooks and RecordRepository's
// writes are not involved.
public sealed class DerivedRecordWriter(IDbContextFactory<LinkbaseDbContext> contextFactory, RecordReader reader)
{
    // Replaces every record of a type a domain module derives, and every link to them, in one transaction. Only the
    // module that owns the type can, and no hooks run. Each link needs one end among the new records, and a relationship
    // the model has. Returns how many records there are now.
    public async Task<int> ReplaceDerivedAsync(
        string domain, string type, IReadOnlyList<DerivedRecord> records, IReadOnlyList<DerivedLink> links,
        long? causeChangeSetId = null, CancellationToken cancellationToken = default)
    {
        var definition = await reader.TypeAsync(type, cancellationToken) ?? throw new InvalidOperationException($"There's no type called {type}.");
        if (definition.Owner != domain)
        {
            throw new InvalidOperationException($"{type} isn't derived by {domain}, so it can't replace them.");
        }

        var prefix = $"{type.ToLowerInvariant()}:";
        var nodes = records.Select(r => new Node
        {
            Id = prefix + r.Key,
            UserId = AppUser.DefaultId,
            Type = type,
            Key = r.Key,
            Name = RecordRepository.Name(new RecordInput(r.Name, r.Values)),
            Props = RecordRepository.Props(definition, new RecordInput(r.Name, r.Values), includeKept: true),
        }).ToList();
        if (nodes.GroupBy(n => n.Key).FirstOrDefault(g => g.Count() > 1) is { } repeated)
        {
            throw new InvalidOperationException($"{type} {repeated.Key} is there more than once.");
        }

        var ids = nodes.Select(n => n.Id).ToHashSet();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var others = links.SelectMany(l => new[] { l.SourceId, l.TargetId }).Where(id => !ids.Contains(id)).Distinct().ToList();
        var types = await db.Nodes.AsNoTracking().Where(n => others.Contains(n.Id)).Select(n => new { n.Id, n.Type }).ToDictionaryAsync(n => n.Id, n => n.Type, cancellationToken);
        foreach (var node in nodes)
        {
            types[node.Id] = type;
        }

        var relationships = (await db.LinkDefinitions.AsNoTracking().Select(d => new { d.SourceType, d.RelType, d.TargetType }).ToListAsync(cancellationToken))
            .Select(d => (d.SourceType, d.RelType, d.TargetType)).ToHashSet();
        foreach (var link in links)
        {
            if (!ids.Contains(link.SourceId) && !ids.Contains(link.TargetId))
            {
                throw new InvalidOperationException($"The link {link.SourceId} {link.RelType} {link.TargetId} has neither end among the {type} records.");
            }

            if (!types.TryGetValue(link.SourceId, out var from) || !types.TryGetValue(link.TargetId, out var to))
            {
                throw new InvalidOperationException($"The link {link.SourceId} {link.RelType} {link.TargetId} has an end that isn't there.");
            }

            if (!relationships.Contains((from, link.RelType, to)))
            {
                throw new InvalidOperationException($"The model has no {from} {link.RelType} {to} relationship.");
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // What the rebuild changes, for the audit trail: records that came, went or differ. The links are the module's own
        // and follow from the records, so they aren't listed.
        var settings = await ChangeRecorder.SettingsAsync(db, cancellationToken);
        var logged = new List<PendingChange>();
        var existing = await db.Nodes.AsNoTracking().Where(n => n.Type == type).Select(n => new { n.Id, n.Name, n.Props }).ToDictionaryAsync(n => n.Id, cancellationToken);
        foreach (var node in nodes)
        {
            if (existing.Remove(node.Id, out var was))
            {
                logged.AddRange(ChangeRecorder.NodeUpdated(node.Id, was.Name, RecordRepository.Values(was.Props), node.Name, RecordRepository.Values(node.Props)));
            }
            else
            {
                logged.Add(ChangeRecorder.NodeCreated(node.Id, node.Name, RecordRepository.Values(node.Props)));
            }
        }

        logged.AddRange(existing.Values.Select(gone => ChangeRecorder.NodeDeleted(gone.Id, gone.Name, RecordRepository.Values(gone.Props))));

        var old = db.NodeLinks.Where(l => l.Source.Type == type || l.Target.Type == type);

        // The rows are replaced, but their labels are not the module's to change: what comes back keeps the label it had.
        var nodeLabels = await db.Nodes.AsNoTracking().Where(n => n.Type == type)
            .Select(n => new { n.Id, n.LabelLevel, n.LabelAny, n.LabelAll }).ToDictionaryAsync(n => n.Id, cancellationToken);
        var linkLabels = (await old.Select(l => new { l.SourceId, l.RelType, l.TargetId, l.LabelLevel, l.LabelAny, l.LabelAll }).ToListAsync(cancellationToken))
            .GroupBy(l => (l.SourceId, l.RelType, l.TargetId))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.LabelLevel).ThenByDescending(l => l.LabelAll.Length).First());
        foreach (var node in nodes)
        {
            if (nodeLabels.TryGetValue(node.Id, out var label))
            {
                (node.LabelLevel, node.LabelAny, node.LabelAll) = (label.LabelLevel, label.LabelAny, label.LabelAll);
            }
        }
        foreach (var group in await old.GroupBy(l => new { SourceType = l.Source.Type, l.RelType, TargetType = l.Target.Type })
                     .Select(g => new { g.Key.SourceType, g.Key.RelType, g.Key.TargetType, Count = g.Count() })
                     .ToListAsync(cancellationToken))
        {
            await RecordRepository.CountAsync(db, group.SourceType, group.RelType, group.TargetType, -group.Count, cancellationToken);
        }

        await old.ExecuteDeleteAsync(cancellationToken);

        // A record that comes back keeps its refs, because its id is the same. The others' refs go with them.
        var kept = ids.ToList();
        await ExternalRefRepository.RemoveForNodesAsync(db, db.Nodes.Where(n => n.Type == type && !kept.Contains(n.Id)).Select(n => n.Id), cancellationToken);
        await db.Nodes.Where(n => n.Type == type).ExecuteDeleteAsync(cancellationToken);
        db.Nodes.AddRange(nodes);
        db.NodeLinks.AddRange(links.Distinct().Select(l =>
        {
            var link = new NodeLink
            {
                SourceId = l.SourceId,
                RelType = l.RelType,
                TargetId = l.TargetId,
                Props = l.Props?.ToJsonString() ?? "{}",
            };
            if (linkLabels.TryGetValue((l.SourceId, l.RelType, l.TargetId), out var label))
            {
                (link.LabelLevel, link.LabelAny, link.LabelAll) = (label.LabelLevel, label.LabelAny, label.LabelAll);
            }

            return link;
        }));
        await db.SaveChangesAsync(cancellationToken);
        foreach (var group in links.Distinct().GroupBy(l => (From: types[l.SourceId], l.RelType, To: types[l.TargetId])))
        {
            await RecordRepository.CountAsync(db, group.Key.From, group.Key.RelType, group.Key.To, group.Count(), cancellationToken);
        }

        await ChangeRecorder.WriteAsync(db, settings, JustificationKind.Derived, new ChangeReason($"{domain} rebuilt its {type} records"), logged,
            causeChangeSetId: causeChangeSetId, cancellationToken: cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return nodes.Count;
    }
}
