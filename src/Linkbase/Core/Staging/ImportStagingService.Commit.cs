using System.Text.Json;
using System.Text.Json.Nodes;
using Linkbase.Core.History;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Linkbase.Core.Staging;

public sealed partial class ImportStagingService
{
    // Adds what's still included, in one transaction. The model's new types, fields and relationships come first. A record
    // whose key is already there, or a link whose ends have gone or that already exists, is skipped, because things may have
    // changed since it was staged. A link with no values counts as there when the two are linked that way at all, so an import
    // that has no values to give doesn't repeat links that have some. The staged items go once they're in. What is added takes
    // the label set on the batch (SetLabelAsync), over the deployment's defaults; what is updated keeps the label it has.
    public async Task<StagedCommit> CommitAsync(long batchId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            return await CommitAsync(db, batchId, cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            if (await LabelOfAsync(batchId, cancellationToken) is not null)
            {
                throw new LinkbaseValidationException(LabelRefusedMessage);
            }

            if (db.DefaultLabels.Refused(ex))
            {
                throw new LinkbaseValidationException(Linkbase.Core.Security.ModelDefaultLabels.RefusedMessage);
            }

            throw;
        }
    }

    private async Task<StagedCommit> CommitAsync(LinkbaseDbContext db, long batchId, CancellationToken cancellationToken)
    {
        var batch = await EnsureStagedAsync(db, batchId, cancellationToken);
        var summary = JsonNode.Parse(batch.RawPayload ?? "{}") as JsonObject ?? [];
        var model = summary["model"] is { } node ? node.Deserialize<ModelChanges>(Json) ?? ModelChanges.None : ModelChanges.None;

        // A type made here has no look of its own, so it gets a colour and icon that no other type in the model has.
        var taken = await db.NodeTypes.AsNoTracking().Select(t => new { t.Color, t.Icon }).ToListAsync(cancellationToken);
        var takenColors = taken.Select(t => t.Color).ToList();
        var takenIcons = taken.Select(t => t.Icon).ToList();

        // Opened through Entity Framework, which is what puts the connection under the viewer's row security.
        await db.Database.OpenConnectionAsync(cancellationToken);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await db.Database.UseTransactionAsync(transaction, cancellationToken);

        var created = new JsonObject();
        var newTypes = new JsonArray();
        foreach (var type in model.Types)
        {
            var (color, icon) = TypeLook.Pick(type, takenColors, takenIcons);
            if (await ExecuteAsync(connection, transaction,
                "INSERT INTO node_type (name, color, icon, sort_order) SELECT @type, @color, @icon, coalesce(max(sort_order), 0) + 1 FROM node_type ON CONFLICT (name) DO NOTHING",
                ("type", type, NpgsqlDbType.Text),
                ("color", color, NpgsqlDbType.Text),
                ("icon", icon, NpgsqlDbType.Text)) > 0)
            {
                newTypes.Add(type);
                takenColors.Add(color);
                takenIcons.Add(icon);
            }
        }

        var newFields = new List<string>();
        foreach (var field in model.Fields)
        {
            if (await ExecuteAsync(connection, transaction,
                "INSERT INTO field_definition (node_type_name, key, type, options) VALUES (@type, @key, @fieldType, @options) ON CONFLICT (node_type_name, key) DO NOTHING",
                ("type", field.Type, NpgsqlDbType.Text),
                ("key", field.Key, NpgsqlDbType.Text),
                ("fieldType", SnakeCaseEnumConverter<FieldType>.ToStore(field.FieldType), NpgsqlDbType.Text),
                ("options", field.Options.Count > 0 ? field.Options.ToArray() : (object)DBNull.Value, NpgsqlDbType.Array | NpgsqlDbType.Text)) > 0)
            {
                newFields.Add($"{field.Type}.{field.Key}");
            }
        }

        var newRelationships = new JsonArray();
        foreach (var relationship in model.Relationships)
        {
            if (await ExecuteAsync(connection, transaction,
                "INSERT INTO link_definition (source_type, rel_type, target_type) VALUES (@from, @rel, @to) ON CONFLICT DO NOTHING",
                ("from", relationship.FromType, NpgsqlDbType.Text),
                ("rel", relationship.RelType, NpgsqlDbType.Text),
                ("to", relationship.ToType, NpgsqlDbType.Text)) > 0)
            {
                newRelationships.Add(new JsonObject { ["from"] = relationship.FromType, ["rel"] = relationship.RelType, ["to"] = relationship.ToType });
            }
        }

        // Records already there that the import has new values for, read before the insert so it can't see its own. A staged
        // record whose key is there is updated only when the import was staged to update, else it is skipped as before.
        var updates = (bool?)summary["update"] == true ? await PlanUpdatesAsync(db, connection, transaction, batchId, cancellationToken) : [];

        // Likewise, links already there, linked this way exactly once, that the import has different values for. Excluded
        // from the insert below so they don't become a second link; applied once the insert has run.
        var linkUpdates = (bool?)summary["update"] == true && (bool?)summary["updateLinks"] != false ? await PlanLinkUpdatesAsync(connection, transaction, batchId, cancellationToken) : [];
        var updatingIds = linkUpdates.Select(u => u.StagedItemId).ToArray();

        // The batch's label and the deployment's defaults, checked against the model as it now is, with this import's own
        // types in it.
        var chosen = Chosen(LabelIn(summary));
        var labels = await db.DefaultLabels.RowsAsync(db, chosen, cancellationToken);
        var records = await ExecuteAsync(connection, transaction,
            """
            INSERT INTO node (id, user_id, type, key, name, props, import_batch_id, label_level, label_any, label_all)
            SELECT s.source_id, @user, s.type, s.key, s.name, s.props, @batch,
                   coalesce(d.level, @level), coalesce(d.any_values, @any), coalesce(d.all_values, @all)
            FROM staged_item s
            LEFT JOIN jsonb_to_recordset(@labels) AS d(type text, level smallint, any_values text[], all_values text[]) ON d.type = s.type
            WHERE s.import_batch_id = @batch AND s.kind = 'record' AND s.included
            ORDER BY s.id
            ON CONFLICT DO NOTHING
            """,
            ("user", AppUser.DefaultId, NpgsqlDbType.Bigint),
            ("batch", batchId, NpgsqlDbType.Bigint),
            ("labels", labels.Types, NpgsqlDbType.Jsonb),
            ("level", labels.Other.Level, NpgsqlDbType.Smallint),
            ("any", labels.Other.Any, NpgsqlDbType.Array | NpgsqlDbType.Text),
            ("all", labels.Other.All, NpgsqlDbType.Array | NpgsqlDbType.Text));

        // One pass: add the links that can be added, and count them by relationship from what was really inserted.
        var counts = new List<(string Source, string Rel, string Target, int Count)>();
        await using (var command = new NpgsqlCommand(
            """
            WITH eligible AS (
                SELECT s.type, s.rel_type, s.source_id, s.target_id, s.target_type, coalesce(s.props, '{}'::jsonb) AS props FROM staged_item s
                WHERE s.import_batch_id = @batch AND s.kind = 'link' AND s.included AND s.id <> ALL(@updating)
                  AND EXISTS (SELECT 1 FROM node n WHERE n.id = s.source_id)
                  AND EXISTS (SELECT 1 FROM node n WHERE n.id = s.target_id)
                  AND NOT EXISTS (SELECT 1 FROM node_link l WHERE l.source_id = s.source_id AND l.rel_type = s.rel_type AND l.target_id = s.target_id AND (coalesce(s.props, '{}'::jsonb) = '{}'::jsonb OR l.props = s.props))
            ),
            added AS (
                INSERT INTO node_link (source_id, rel_type, target_id, props, import_batch_id, label_level, label_any, label_all)
                SELECT DISTINCT e.source_id, e.rel_type, e.target_id, e.props, @batch,
                       coalesce(d.level, @level), coalesce(d.any_values, @any), coalesce(d.all_values, @all)
                FROM eligible e
                LEFT JOIN jsonb_to_recordset(@labels) AS d(source_type text, rel_type text, target_type text, level smallint, any_values text[], all_values text[])
                  ON d.source_type = e.type AND d.rel_type = e.rel_type AND d.target_type = e.target_type
                RETURNING source_id, rel_type, target_id, props
            )
            SELECT e.type, e.rel_type, e.target_type, count(*)::int
            FROM added a JOIN eligible e ON e.source_id = a.source_id AND e.rel_type = a.rel_type AND e.target_id = a.target_id AND e.props = a.props
            GROUP BY e.type, e.rel_type, e.target_type
            """, connection, transaction)
        { CommandTimeout = 0 })
        {
            command.Parameters.Add(new NpgsqlParameter("batch", NpgsqlDbType.Bigint) { Value = batchId });
            command.Parameters.Add(new NpgsqlParameter("updating", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = updatingIds });
            command.Parameters.Add(new NpgsqlParameter("labels", NpgsqlDbType.Jsonb) { Value = labels.Links });
            command.Parameters.Add(new NpgsqlParameter("level", NpgsqlDbType.Smallint) { Value = labels.Other.Level });
            command.Parameters.Add(new NpgsqlParameter("any", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = labels.Other.Any });
            command.Parameters.Add(new NpgsqlParameter("all", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = labels.Other.All });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                counts.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3)));
            }
        }

        foreach (var update in updates)
        {
            await ExecuteAsync(connection, transaction,
                "UPDATE node SET name = @name, props = @props, updated_at = now() WHERE id = @id",
                ("name", update.NewName, NpgsqlDbType.Text),
                ("props", update.NewProps, NpgsqlDbType.Jsonb),
                ("id", update.Id, NpgsqlDbType.Text));
        }

        foreach (var update in linkUpdates)
        {
            await ExecuteAsync(connection, transaction,
                "UPDATE node_link SET props = @props WHERE id = @id",
                ("props", update.NewProps, NpgsqlDbType.Jsonb),
                ("id", update.LinkId, NpgsqlDbType.Bigint));
        }

        // A link that would break a type's hierarchy stops the commit, which rolls back, and the batch stays staged. A record
        // arriving without its parent is fine, since an import of records adds no links.
        await HierarchyChecks.CheckAsync(connection, transaction, batchId, requireParent: false, cancellationToken);

        foreach (var (source, rel, target, count) in counts)
        {
            await ExecuteAsync(connection, transaction,
                "UPDATE link_definition SET links = links + @added WHERE source_type = @from AND rel_type = @rel AND target_type = @to",
                ("added", (long)count, NpgsqlDbType.Bigint),
                ("from", source, NpgsqlDbType.Text),
                ("rel", rel, NpgsqlDbType.Text),
                ("to", target, NpgsqlDbType.Text));
        }

        // Where the records came from. A source's id belongs to one record, so one that's there already is left.
        var refs = summary["refs"] is { } refsNode ? refsNode.Deserialize<List<StagedRef>>(Json) ?? [] : [];
        foreach (var reference in refs)
        {
            await ExecuteAsync(connection, transaction,
                """
                INSERT INTO external_ref (node_id, node_type, source, external_id, url, import_batch_id)
                SELECT @node, @type, @source, @external, @url, @batch WHERE EXISTS (SELECT 1 FROM node WHERE id = @node)
                ON CONFLICT DO NOTHING
                """,
                ("node", reference.NodeId, NpgsqlDbType.Text),
                ("type", reference.Type, NpgsqlDbType.Text),
                ("source", SnakeCaseEnumConverter<DataSource>.ToStore(batch.Source), NpgsqlDbType.Text),
                ("external", reference.ExternalId, NpgsqlDbType.Text),
                ("url", reference.Url, NpgsqlDbType.Text),
                ("batch", batchId, NpgsqlDbType.Bigint));
        }

        var links = counts.Sum(c => c.Count);

        // The batch stands for everything it added, so the trail has one entry for it rather than a row for each record and
        // link. The record's own history starts from the batch (see HistoryRepository). New types, fields and relationships
        // are listed, because they change the model.
        var logged = new List<PendingChange>
        {
            new(ChangeEntityKind.ImportBatch, batchId.ToString(System.Globalization.CultureInfo.InvariantCulture), ChangeOp.Create,
                NewValue: JsonSerializer.Serialize(new { records, links, updated = updates.Count + linkUpdates.Count })),
        };
        logged.AddRange(updates.SelectMany(u => ChangeRecorder.NodeUpdated(u.Id, u.OldName, RecordRepository.Values(u.OldProps), u.NewName, RecordRepository.Values(u.NewProps))));
        logged.AddRange(linkUpdates.SelectMany(u => ChangeRecorder.LinkUpdated(u.SourceId, u.RelType, u.TargetId, RecordRepository.Values(u.OldProps), RecordRepository.Values(u.NewProps))));
        logged.AddRange(newTypes.Select(t => new PendingChange(ChangeEntityKind.Definition, $"type:{t}", ChangeOp.Create)));
        logged.AddRange(newFields.Select(f => new PendingChange(ChangeEntityKind.Definition, $"field:{f}", ChangeOp.Create)));
        logged.AddRange(newRelationships.OfType<JsonObject>().Select(r => new PendingChange(
            ChangeEntityKind.Definition, $"relationship:{(string?)r["from"]} {(string?)r["rel"]} {(string?)r["to"]}", ChangeOp.Create)));
        var changeSet = await ChangeRecorder.WriteAsync(connection, transaction, (await ChangeRecorder.SettingsAsync(db, cancellationToken)).Record,
            JustificationKind.Import, $"Import #{batchId} committed", batch.SourceUrl, logged,
            importBatchId: batchId, actor: await users.IdAsync(cancellationToken), cancellationToken: cancellationToken);

        await ExecuteAsync(connection, transaction, "DELETE FROM staged_item WHERE import_batch_id = @batch", ("batch", batchId, NpgsqlDbType.Bigint));

        created["types"] = newTypes;
        created["relationships"] = newRelationships;
        await ExecuteAsync(connection, transaction,
            "UPDATE import_batch SET status = 'committed', raw_payload = raw_payload || jsonb_build_object('added', @added, 'updated', @updated, 'created', @created::jsonb), updated_at = now() WHERE id = @batch",
            ("added", records + links, NpgsqlDbType.Integer),
            ("updated", updates.Count + linkUpdates.Count, NpgsqlDbType.Integer),
            ("created", created.ToJsonString(), NpgsqlDbType.Text),
            ("batch", batchId, NpgsqlDbType.Bigint));
        await transaction.CommitAsync(cancellationToken);
        await db.Database.UseTransactionAsync(null, cancellationToken);
        var changes = await ChangesAsync(db, batchId, removing: false, [], cancellationToken);
        var watched = _hooks.Watched;
        changes.AddRange(updates.Where(u => watched.Contains(u.Type)).Select(u =>
            new RecordChange(RecordChangeKind.Updated, u.Type, u.Id, RecordRepository.Values(u.OldProps), RecordRepository.Values(u.NewProps))));
        changes.AddRange(linkUpdates.Where(u => watched.Contains(u.SourceType) || watched.Contains(u.TargetType)).SelectMany(u =>
        {
            var before = RecordRepository.Values(u.OldProps);
            var after = RecordRepository.Values(u.NewProps);
            return new[]
            {
                new RecordChange(RecordChangeKind.LinkUpdated, u.SourceType, u.SourceId, before, after, u.RelType, u.TargetId),
                new RecordChange(RecordChangeKind.LinkUpdated, u.TargetType, u.TargetId, before, after, u.RelType, u.SourceId),
            };
        }));
        await _hooks.AfterChangeAsync(changes, changeSet, cancellationToken);

        return new StagedCommit(batchId, records, links) { Updated = updates.Count + linkUpdates.Count };
    }

    private sealed record PlannedUpdate(string Id, string Type, string OldName, string OldProps, string NewName, string NewProps);

    private sealed record PlannedLinkUpdate(long StagedItemId, long LinkId, string SourceId, string SourceType, string RelType, string TargetId, string TargetType, string OldProps, string NewProps);

    // The staged links already there, linked exactly once, whose values the file would change. Read before the insert
    // above runs, so it sees what was there beforehand, not what the import itself might add.
    private static async Task<List<PlannedLinkUpdate>> PlanLinkUpdatesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, long batchId, CancellationToken cancellationToken)
    {
        var found = new List<PlannedLinkUpdate>();
        await using var command = new NpgsqlCommand(
            """
            SELECT s.id, l.id, l.source_id, src.type, l.rel_type, l.target_id, tgt.type, l.props::text, (l.props || coalesce(s.props, '{}'::jsonb))::text
            FROM staged_item s
            JOIN node_link l ON l.source_id = s.source_id AND l.rel_type = s.rel_type AND l.target_id = s.target_id
            JOIN node src ON src.id = l.source_id
            JOIN node tgt ON tgt.id = l.target_id
            WHERE s.import_batch_id = @batch AND s.kind = 'link' AND s.included
              AND (SELECT count(*) FROM node_link l2 WHERE l2.source_id = s.source_id AND l2.rel_type = s.rel_type AND l2.target_id = s.target_id) = 1
            ORDER BY s.id
            """, connection, transaction)
        { CommandTimeout = 0 };
        command.Parameters.Add(new NpgsqlParameter("batch", NpgsqlDbType.Bigint) { Value = batchId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var oldProps = reader.GetString(7);
            var newProps = reader.GetString(8);
            if (!RecordRepository.Values(oldProps).OrderBy(v => v.Key).SequenceEqual(RecordRepository.Values(newProps).OrderBy(v => v.Key)))
            {
                found.Add(new PlannedLinkUpdate(
                    reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), oldProps, newProps));
            }
        }

        return found;
    }

    // The staged records whose key is already there, with what each would become: the staged name, and the record's values with
    // the staged ones laid over them. Those that would come out the same aren't included.
    private async Task<List<PlannedUpdate>> PlanUpdatesAsync(LinkbaseDbContext db, NpgsqlConnection connection, NpgsqlTransaction transaction, long batchId, CancellationToken cancellationToken)
    {
        var rows = new List<(PlannedUpdate Update, string Staged)>();
        await using var command = new NpgsqlCommand(
            """
            SELECT n.id, n.type, n.name, n.props::text, s.name, coalesce(s.props, '{}'::jsonb)::text
            FROM staged_item s JOIN node n ON n.id = s.source_id
            WHERE s.import_batch_id = @batch AND s.kind = 'record' AND s.included
            ORDER BY s.id
            """, connection, transaction)
        { CommandTimeout = 0 };
        command.Parameters.Add(new NpgsqlParameter("batch", NpgsqlDbType.Bigint) { Value = batchId });
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((new PlannedUpdate(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? reader.GetString(2) : reader.GetString(4), reader.GetString(3)), reader.GetString(5)));
            }
        }

        var hidden = await HiddenAsync(db, rows.Select(r => r.Update.Id), cancellationToken);
        var found = new List<PlannedUpdate>();
        foreach (var (current, staged) in rows)
        {
            var props = JsonNode.Parse(current.OldProps) as JsonObject ?? [];
            foreach (var (key, value) in JsonNode.Parse(Unmasked(hidden, current.Type, current.Id, staged)) as JsonObject ?? [])
            {
                props[key] = value?.DeepClone();
            }

            var update = current with { NewProps = props.ToJsonString() };
            if (update.NewName != update.OldName || !RecordRepository.Values(update.OldProps).OrderBy(v => v.Key).SequenceEqual(RecordRepository.Values(update.NewProps).OrderBy(v => v.Key)))
            {
                found.Add(update);
            }
        }

        return found;
    }
}
