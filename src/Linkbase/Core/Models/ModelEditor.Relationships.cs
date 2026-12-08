using Linkbase.Core.History;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Linkbase.Core.Models;

// Every write here runs inside WriteAsync (ModelEditor.cs), which writes the audit trail through ChangeRecorder in the
// same transaction.
public sealed partial class ModelEditor
{
    public async Task AddRelationshipAsync(
        string from, string rel, string to, bool required = false, int? max = null, ChangeReason? reason = null, string? inverse = null,
        CancellationToken cancellationToken = default)
    {
        rel = rel.Trim();
        CheckRelType(rel);
        CheckMax(max);
        inverse = CleanInverse(inverse);
        await WriteAsync(reason, async (db, changes) =>
        {
            await EditableTypeAsync(db, from, cancellationToken);
            await EditableTypeAsync(db, to, cancellationToken);
            if (await db.LinkDefinitions.AnyAsync(l => l.SourceType == from && l.RelType == rel && l.TargetType == to, cancellationToken))
            {
                throw new LinkbaseValidationException($"There is already a relationship {from} {rel} {to}.");
            }

            if (required)
            {
                await RequireWholeViewAsync(db, FieldHome.OfType(from), cancellationToken);
            }

            if (required && await db.Nodes.AnyAsync(n => n.Type == from, cancellationToken))
            {
                throw new LinkbaseValidationException($"{from} already has records with no {rel} link, so this can't start out required. Add it optional, link them, then make it required.");
            }

            // A name has one inverse, so a new relationship with a name already in use takes that name's, unless it gives its own.
            var existing = await db.LinkDefinitions.AsNoTracking().Where(l => l.RelType == rel && l.Inverse != null).Select(l => l.Inverse).FirstOrDefaultAsync(cancellationToken);
            var effective = inverse ?? existing;
            await CheckInverseAsync(db, rel, effective, null, cancellationToken);
            await ExecuteAsync(db, "INSERT INTO link_definition (source_type, rel_type, target_type, required, max_links, inverse) VALUES (@from, @rel, @to, @required, @max, @inverse)",
                [Text("from", from), Text("rel", rel), Text("to", to), new Param("required", required, NpgsqlDbType.Boolean), new Param("max", max, NpgsqlDbType.Integer), new Param("inverse", effective, NpgsqlDbType.Text)], cancellationToken);
            changes.Add(Defined(RelEntity(from, rel, to), ChangeOp.Create, to: Json(new { from, rel, to, required, max, inverse = effective })));
            if (inverse is not null)
            {
                await ApplyInverseAsync(db, changes, rel, inverse, cancellationToken);
            }
        }, cancellationToken);
    }

    // Renames a relationship. Every link of it keeps its ends and values; only its name changes.
    public async Task RenameRelationshipAsync(string from, string rel, string to, string newRel, ChangeReason? reason = null, CancellationToken cancellationToken = default)
    {
        newRel = newRel.Trim();
        CheckRelType(newRel);
        await WriteAsync(reason, async (db, changes) =>
        {
            await RelationshipAsync(db, from, rel, to, cancellationToken);
            if (newRel == rel)
            {
                throw new LinkbaseValidationException("That relationship already has that name.");
            }

            if (await db.LinkDefinitions.AnyAsync(l => l.SourceType == from && l.RelType == newRel && l.TargetType == to, cancellationToken))
            {
                throw new LinkbaseValidationException($"There is already a relationship {from} {newRel} {to}.");
            }

            await RequireWholeViewAsync(db, FieldHome.OfLink(from, rel, to), cancellationToken);

            // A symmetric relationship stays symmetric, and a name already in use keeps its own inverse. Otherwise the inverse
            // moves with the name, unless other relationships still use the old name and so keep it.
            var current = await RelationshipAsync(db, from, rel, to, cancellationToken);
            var shared = await db.LinkDefinitions.AnyAsync(l => l.RelType == rel && (l.SourceType != from || l.TargetType != to), cancellationToken);
            var carried = current.Inverse == rel ? newRel : shared ? null : current.Inverse;
            var inUse = await db.LinkDefinitions.AsNoTracking().Where(l => l.RelType == newRel && l.Inverse != null).Select(l => l.Inverse).FirstOrDefaultAsync(cancellationToken);
            var inverse = inUse ?? carried;
            await CheckInverseAsync(db, newRel, inverse, shared ? null : rel, cancellationToken);
            Change(changes, RelEntity(from, rel, to), "inverse", current.Inverse, inverse);
            await ExecuteAsync(db, "UPDATE link_definition SET rel_type = @newRel, inverse = @inverse WHERE source_type = @from AND rel_type = @rel AND target_type = @to",
                [Text("from", from), Text("rel", rel), Text("to", to), Text("newRel", newRel), new Param("inverse", inverse, NpgsqlDbType.Text)], cancellationToken);
            if (inUse is null && inverse is not null)
            {
                await ApplyInverseAsync(db, changes, newRel, inverse, cancellationToken);
            }
            await ExecuteAsync(db, "UPDATE node_link SET rel_type = @newRel WHERE rel_type = @rel AND source_id IN (SELECT id FROM node WHERE type = @from) AND target_id IN (SELECT id FROM node WHERE type = @to)",
                [Text("from", from), Text("rel", rel), Text("to", to), Text("newRel", newRel)], cancellationToken);
            if (from == to)
            {
                await ExecuteAsync(db, "UPDATE node_type SET hierarchy_rel = @newRel WHERE name = @from AND hierarchy_rel = @rel",
                    [Text("from", from), Text("rel", rel), Text("newRel", newRel)], cancellationToken);
            }

            changes.Add(Defined(RelEntity(from, rel, to), ChangeOp.Update, "rel_type", rel, newRel));
        }, cancellationToken);
    }

    // Turns a relationship required, or takes that away; sets or clears its max links per record and its inverse name. The
    // inverse belongs to the name, so it applies to every relationship with that name, and none clears it from all of them.
    public async Task SetRelationshipRulesAsync(string from, string rel, string to, bool required, int? max, ChangeReason? reason = null, string? inverse = null,
        CancellationToken cancellationToken = default)
    {
        CheckMax(max);
        inverse = CleanInverse(inverse);
        await WriteAsync(reason, async (db, changes) =>
        {
            var current = await RelationshipAsync(db, from, rel, to, cancellationToken);
            if (required != current.Required || max != current.MaxLinks)
            {
                RefuseWatched(from, $"change {from} {rel} {to}");
                RefuseWatched(to, $"change {from} {rel} {to}");
            }

            // Only a rule that gets stricter depends on what is already there.
            if (required && !current.Required)
            {
                await RequireWholeViewAsync(db, FieldHome.OfType(from), cancellationToken);
            }

            if ((required && !current.Required) || (max is not null && (current.MaxLinks is null || max < current.MaxLinks)))
            {
                await RequireWholeViewAsync(db, FieldHome.OfLink(from, rel, to), cancellationToken);
            }

            await CheckInverseAsync(db, rel, inverse, null, cancellationToken);
            await ApplyInverseAsync(db, changes, rel, inverse, cancellationToken);
            if (required && !current.Required
                && await CountAsync(db, "SELECT count(*) FROM node n WHERE n.type = @from AND NOT EXISTS (SELECT 1 FROM node_link l JOIN node t ON t.id = l.target_id WHERE l.source_id = n.id AND l.rel_type = @rel AND t.type = @to)",
                    [Text("from", from), Text("rel", rel), Text("to", to)], cancellationToken) is > 0 and var missing)
            {
                throw new LinkbaseValidationException($"{missing:N0} {from} record(s) have no {rel} {to} link, so this can't be required yet. Link them first.");
            }

            if (max is not null
                && await CountAsync(db,
                    """
                    SELECT count(*) FROM (
                        SELECT n.id FROM node n JOIN node_link l ON l.source_id = n.id AND l.rel_type = @rel JOIN node t ON t.id = l.target_id AND t.type = @to
                        WHERE n.type = @from GROUP BY n.id HAVING count(*) > @max
                    ) s
                    """, [Text("from", from), Text("rel", rel), Text("to", to), new Param("max", max, NpgsqlDbType.Integer)], cancellationToken) is > 0 and var over)
            {
                throw new LinkbaseValidationException($"{over:N0} {from} record(s) already have more than {max} {rel} {to} link(s). Remove some first.");
            }

            Change(changes, RelEntity(from, rel, to), "required", current.Required.ToString().ToLowerInvariant(), required.ToString().ToLowerInvariant());
            Change(changes, RelEntity(from, rel, to), "max_links", current.MaxLinks?.ToString(System.Globalization.CultureInfo.InvariantCulture), max?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await ExecuteAsync(db, "UPDATE link_definition SET required = @required, max_links = @max WHERE source_type = @from AND rel_type = @rel AND target_type = @to",
                [Text("from", from), Text("rel", rel), Text("to", to), new Param("required", required, NpgsqlDbType.Boolean), new Param("max", max, NpgsqlDbType.Integer)], cancellationToken);
        }, cancellationToken);
    }

    // Removes a relationship that has no links. Links carry history as the record's own, so the relationship is cleared
    // of them first, by hand, rather than deleting them here.
    public async Task DeleteRelationshipAsync(string from, string rel, string to, ChangeReason? reason = null, CancellationToken cancellationToken = default)
    {
        await WriteAsync(reason, async (db, changes) =>
        {
            await RelationshipAsync(db, from, rel, to, cancellationToken);
            RefuseWatched(from, $"delete {from} {rel} {to}");
            RefuseWatched(to, $"delete {from} {rel} {to}");
            if (from == to && await db.NodeTypes.AsNoTracking().AnyAsync(t => t.Name == from && t.HierarchyRel == rel, cancellationToken))
            {
                throw new LinkbaseValidationException($"{from}'s hierarchy goes via {rel}. Take the hierarchy away first.");
            }

            await RequireWholeViewAsync(db, FieldHome.OfLink(from, rel, to), cancellationToken);
            if (await db.NodeLinks.AnyAsync(l => l.RelType == rel && l.Source.Type == from && l.Target.Type == to, cancellationToken))
            {
                throw new LinkbaseValidationException($"{from} {rel} {to} still has links. Remove them first.");
            }

            await ExecuteAsync(db, "DELETE FROM link_attribute WHERE link_definition_id = (SELECT id FROM link_definition WHERE source_type = @from AND rel_type = @rel AND target_type = @to)",
                [Text("from", from), Text("rel", rel), Text("to", to)], cancellationToken);
            await ExecuteAsync(db, "DELETE FROM link_definition WHERE source_type = @from AND rel_type = @rel AND target_type = @to",
                [Text("from", from), Text("rel", rel), Text("to", to)], cancellationToken);
            changes.Add(Defined(RelEntity(from, rel, to), ChangeOp.Delete, from: Json(new { from, rel, to })));
        }, cancellationToken);
    }

    private static string RelEntity(string from, string rel, string to) => $"relationship:{from} {rel} {to}";

    private static void CheckRelType(string rel)
    {
        if (!ModelFile.RelType().IsMatch(rel))
        {
            throw new LinkbaseValidationException("A relationship's name is capitals, digits and underscores, such as SUPPLIES.");
        }
    }

    private static string? CleanInverse(string? inverse)
    {
        inverse = string.IsNullOrWhiteSpace(inverse) ? null : inverse.Trim();
        if (inverse is not null && !ModelFile.RelType().IsMatch(inverse))
        {
            throw new LinkbaseValidationException("An inverse name is capitals, digits and underscores, such as EMPLOYS.");
        }

        return inverse;
    }

    // Neither a name nor an inverse can be one already read the other way, or two relationships would read alike. An inverse
    // that is its own name is allowed: that's a relationship that reads the same both ways. `renaming` is a name about to go.
    private static async Task CheckInverseAsync(LinkbaseDbContext db, string rel, string? inverse, string? renaming, CancellationToken cancellationToken)
    {
        if (await db.LinkDefinitions.AsNoTracking().AnyAsync(l => l.Inverse == rel && l.RelType != rel, cancellationToken))
        {
            throw new LinkbaseValidationException($"{rel} is already the inverse of a relationship, so it can't also be a relationship's name.");
        }

        if (inverse is null || inverse == rel)
        {
            return;
        }

        if (await db.LinkDefinitions.AsNoTracking().AnyAsync(l => l.RelType == inverse, cancellationToken))
        {
            throw new LinkbaseValidationException($"{inverse} is already the name of a relationship, so it can't be {rel}'s inverse.");
        }

        if (await db.LinkDefinitions.AsNoTracking().AnyAsync(l => l.Inverse == inverse && l.RelType != rel && l.RelType != renaming, cancellationToken))
        {
            throw new LinkbaseValidationException($"{inverse} is already the inverse of another relationship.");
        }
    }

    // Gives every relationship with this name the inverse, recording each one that changes.
    private static async Task ApplyInverseAsync(LinkbaseDbContext db, List<PendingChange> changes, string rel, string? inverse, CancellationToken cancellationToken)
    {
        var stale = await db.LinkDefinitions.AsNoTracking().Where(l => l.RelType == rel && l.Inverse != inverse)
            .Select(l => new { l.SourceType, l.TargetType, l.Inverse }).ToListAsync(cancellationToken);
        foreach (var definition in stale)
        {
            Change(changes, RelEntity(definition.SourceType, rel, definition.TargetType), "inverse", definition.Inverse, inverse);
        }

        if (stale.Count > 0)
        {
            await ExecuteAsync(db, "UPDATE link_definition SET inverse = @inverse WHERE rel_type = @rel",
                [Text("rel", rel), new Param("inverse", inverse, NpgsqlDbType.Text)], cancellationToken);
        }
    }

    private static void CheckMax(int? max)
    {
        if (max is < 1)
        {
            throw new LinkbaseValidationException("A max of 1 or more, or leave it with no limit.");
        }
    }

    private static async Task<LinkDefinition> RelationshipAsync(LinkbaseDbContext db, string from, string rel, string to, CancellationToken cancellationToken) =>
        await db.LinkDefinitions.AsNoTracking().SingleOrDefaultAsync(l => l.SourceType == from && l.RelType == rel && l.TargetType == to, cancellationToken)
        ?? throw new LinkbaseValidationException($"There is no relationship {from} {rel} {to}.");
}
