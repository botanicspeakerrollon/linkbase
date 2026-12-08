using System.Collections.Concurrent;
using System.Data.Common;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Linkbase.Core.Security;

// What the viewers' role may do with a table, and why that is safe.
public enum ViewerAccess
{
    // A row policy decides which rows each viewer reaches.
    Policy,

    // Says how the model is shaped and nothing about its records.
    Definitions,

    // Holds record data or facts about records and has no policy, so every repository that reads it must filter
    // (docs/history/read-path-audit.md).
    FilteredInCode,

    // Written while a viewer saves, and read only by the owner.
    AddOnly,

    ReadOnly,

    // Only the owner touches it.
    None,
}

// Turns Postgres row-level security on or off for one model's database. It has to run as the database owner, so callers pass
// a context they made themselves (as `model` commands do), never one from the circuit's factory. Everything is in one
// transaction, so a failed step can't leave security on with no policy. See docs/history/security-design.md, "Postgres mechanics".
public static class RowSecurity
{
    // The role viewers' queries run as. It's a plain role that can't bypass policies; the connection sets it per query.
    public const string AppRole = "linkbase_app";

    // Every table and view, and what the viewers' role gets. The role is given nothing else, so a table added later is
    // closed until it is listed here, and RowSecurityTableTests fails until it is.
    public static readonly IReadOnlyDictionary<string, ViewerAccess> Tables = new Dictionary<string, ViewerAccess>(StringComparer.Ordinal)
    {
        ["node"] = ViewerAccess.Policy,
        ["node_link"] = ViewerAccess.Policy,
        ["external_ref"] = ViewerAccess.Policy,
        ["node_property_label"] = ViewerAccess.Policy,
        ["refresh_state"] = ViewerAccess.Policy,
        ["upload_log"] = ViewerAccess.Policy,
        ["upload_content"] = ViewerAccess.Policy,
        ["change"] = ViewerAccess.Policy, // entries about the model or an import point at no record: filtered in code
        ["graph_nodes"] = ViewerAccess.Policy,
        ["graph_edges"] = ViewerAccess.Policy,

        ["node_type"] = ViewerAccess.Definitions,
        ["field_definition"] = ViewerAccess.Definitions,
        ["hierarchy_level"] = ViewerAccess.Definitions,
        ["link_attribute"] = ViewerAccess.Definitions,
        ["link_definition"] = ViewerAccess.Definitions, // its link counts cover every link: filtered in code
        ["model_setting"] = ViewerAccess.Definitions,

        ["change_set"] = ViewerAccess.FilteredInCode,
        ["justification"] = ViewerAccess.FilteredInCode,
        ["import_batch"] = ViewerAccess.FilteredInCode,
        ["staged_item"] = ViewerAccess.FilteredInCode,
        ["saved_view"] = ViewerAccess.FilteredInCode,
        ["watch"] = ViewerAccess.FilteredInCode,
        ["watch_notification"] = ViewerAccess.FilteredInCode,

        ["change_event"] = ViewerAccess.AddOnly,
        ["__EFMigrationsHistory"] = ViewerAccess.ReadOnly,

        ["api_key"] = ViewerAccess.None,
        ["app_user"] = ViewerAccess.None,
        ["data_protection_key"] = ViewerAccess.None,
        ["hook_position"] = ViewerAccess.None,
        ["refresh_definition_state"] = ViewerAccess.None,
        ["user_model"] = ViewerAccess.None,
    };

    // The kinds of history entry that point at no record or link. Every other kind is shown only with what it points at, so a
    // kind added later is hidden until it is listed here or the policy learns where it points.
    public static readonly IReadOnlySet<ChangeEntityKind> ChangesAboutNoRecord = new HashSet<ChangeEntityKind> { ChangeEntityKind.Definition, ChangeEntityKind.ImportBatch };

    private static string NoRecordKinds => string.Join(", ", ChangesAboutNoRecord.Select(k => $"'{SnakeCaseEnumConverter<ChangeEntityKind>.ToStore(k)}'").Order(StringComparer.Ordinal));

    // Takes everything back first, so a database secured before a table was listed as closed ends up the same as a new one.
    private static string GrantScript => string.Join('\n', new[]
    {
        $"alter default privileges in schema public revoke select, insert, update, delete on tables from {AppRole};",
        $"revoke all on all tables in schema public from {AppRole};",
    }.Concat(Tables.Where(t => t.Value != ViewerAccess.None).Select(t =>
        $"grant {t.Value switch { ViewerAccess.ReadOnly => "select", ViewerAccess.AddOnly => "select, insert", _ => "select, insert, update, delete" }} on \"{t.Key}\" to {AppRole};")));

    // Brings a database that already has row security up to what this version asks for. Run after migrating.
    public static async Task UpgradeAsync(LinkbaseDbContext db, CancellationToken cancellationToken = default)
    {
        if (await IsEnabledAsync(db, cancellationToken))
        {
            await EnableAsync(db, cancellationToken);
        }
    }

    public static async Task<bool> IsEnabledAsync(LinkbaseDbContext db, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<bool>($"select coalesce((select relrowsecurity from pg_class where oid = 'public.node'::regclass), false) as \"Value\"")
            .SingleAsync(cancellationToken);

    public static async Task EnableAsync(LinkbaseDbContext db, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(Escape(EnableScript), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        RowSecurityState.Forget();
    }

    public static async Task DisableAsync(LinkbaseDbContext db, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(Escape(DisableScript), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        RowSecurityState.Forget();
    }

    // ExecuteSqlRaw treats braces as format placeholders, and the scripts have array literals.
    private static string Escape(string sql) => sql.Replace("{", "{{").Replace("}", "}}");

    // The helper functions read the viewer from session settings. Wrapped in (select ...) they are evaluated once per
    // statement, not per row, which suits the link table (big, reached through indexes on its ends, where the planner's guess
    // doesn't matter). The node policy is left unwrapped, so the planner can see the viewer. The test is written out in each policy: wrapped in a function of its own, Postgres can't inline
    // it, and it measured twelve times slower because the settings were read for every row. There are no GIN indexes on the
    // label arrays: with most rows unrestricted they aren't selective, and the planner scanned them whole (docs/performance.md).
    // A property's label on one record is visible with its record. Changing or removing one needs the viewer to pass it too, or a
    // viewer who is kept from a value could lift the restriction. The test is written out, for the same reason as the node policy.
    public static readonly string PropertyLabelPolicies = $$"""
        grant select, insert, update, delete on node_property_label to {{AppRole}};
        drop policy if exists linkbase_npl_select on node_property_label;
        drop policy if exists linkbase_npl_insert on node_property_label;
        drop policy if exists linkbase_npl_update on node_property_label;
        drop policy if exists linkbase_npl_delete on node_property_label;
        create policy linkbase_npl_select on node_property_label for select to {{AppRole}}
          using (exists (select 1 from node n where n.id = node_id));
        create policy linkbase_npl_insert on node_property_label for insert to {{AppRole}}
          with check (exists (select 1 from node n where n.id = node_id)
                 and label_level <= linkbase_sec.viewer_level() and label_any && linkbase_sec.viewer_any() and label_all <@ linkbase_sec.viewer_all());
        create policy linkbase_npl_update on node_property_label for update to {{AppRole}}
          using (exists (select 1 from node n where n.id = node_id)
                 and label_level <= linkbase_sec.viewer_level() and label_any && linkbase_sec.viewer_any() and label_all <@ linkbase_sec.viewer_all())
          with check (exists (select 1 from node n where n.id = node_id)
                 and label_level <= linkbase_sec.viewer_level() and label_any && linkbase_sec.viewer_any() and label_all <@ linkbase_sec.viewer_all());
        create policy linkbase_npl_delete on node_property_label for delete to {{AppRole}}
          using (exists (select 1 from node n where n.id = node_id)
                 and label_level <= linkbase_sec.viewer_level() and label_any && linkbase_sec.viewer_any() and label_all <@ linkbase_sec.viewer_all());
        alter table node_property_label enable row level security;
        """;

    // Makes the role and gives it to whoever is connected. A role belongs to the whole server, so setting up two databases at
    // once can find it missing in both, and the one that creates it second fails unless that is ignored. The check stays,
    // because a user who may not create roles must still be able to use one that is there.
    public static string RoleScript(string role) => $$"""
        do $role$ begin
          if not exists (select from pg_roles where rolname = '{{role}}') then
            begin
              create role {{role}} nologin;
            exception when duplicate_object or unique_violation then null;
            end;
          end if;
        end $role$;
        grant {{role}} to current_user;
        """;

    private static string EnableScript => $$"""
        create schema if not exists linkbase_sec;

        {{RoleScript(AppRole)}}

        create or replace function linkbase_sec.viewer_level() returns int language sql stable parallel safe as
          $f$ select coalesce(nullif(current_setting('linkbase.level', true), '')::int, -1) $f$;
        create or replace function linkbase_sec.viewer_any() returns text[] language sql stable parallel safe as
          $f$ select coalesce(nullif(current_setting('linkbase.any', true), '')::text[], '{}') $f$;
        create or replace function linkbase_sec.viewer_all() returns text[] language sql stable parallel safe as
          $f$ select coalesce(nullif(current_setting('linkbase.all', true), '')::text[], '{}') $f$;
        grant usage on schema linkbase_sec to {{AppRole}};
        grant usage on schema public to {{AppRole}};
        {{GrantScript}}
        grant usage, select on all sequences in schema public to {{AppRole}};
        alter default privileges in schema public grant usage, select on sequences to {{AppRole}};

        -- Not wrapped in (select ...), unlike the link policy below: the planner reads a stable function's value while planning,
        -- so it knows how many rows pass and walks the (type, name) index for "first 100". Wrapped, the value is hidden, the
        -- planner guesses almost nothing passes, and it sorts the whole table instead (a second, not a millisecond).
        drop policy if exists linkbase_node on node;
        create policy linkbase_node on node for all to {{AppRole}}
          using (label_level <= linkbase_sec.viewer_level() and label_any && linkbase_sec.viewer_any() and label_all <@ linkbase_sec.viewer_all())
          with check (label_level <= linkbase_sec.viewer_level() and label_any && linkbase_sec.viewer_any() and label_all <@ linkbase_sec.viewer_all());

        -- A link shows only if its own label passes and both its records are visible (node's policy filters the subqueries).
        drop policy if exists linkbase_node_link on node_link;
        create policy linkbase_node_link on node_link for all to {{AppRole}}
          using (label_level <= (select linkbase_sec.viewer_level()) and label_any && (select linkbase_sec.viewer_any()) and label_all <@ (select linkbase_sec.viewer_all())
                 and exists (select 1 from node s where s.id = source_id)
                 and exists (select 1 from node t where t.id = target_id))
          with check (label_level <= (select linkbase_sec.viewer_level()) and label_any && (select linkbase_sec.viewer_any()) and label_all <@ (select linkbase_sec.viewer_all())
                 and exists (select 1 from node s where s.id = source_id)
                 and exists (select 1 from node t where t.id = target_id));

        -- Where a node came from is visible only with the node.
        drop policy if exists linkbase_external_ref on external_ref;
        create policy linkbase_external_ref on external_ref for all to {{AppRole}}
          using (exists (select 1 from node n where n.id = node_id))
          with check (exists (select 1 from node n where n.id = node_id));

        -- How a record's refreshed values stand, and the files attached to it, are visible only with the record. A file's
        -- own label is checked in code as well (UploadService).
        drop policy if exists linkbase_refresh_state on refresh_state;
        create policy linkbase_refresh_state on refresh_state for all to {{AppRole}}
          using (exists (select 1 from node n where n.id = node_id))
          with check (exists (select 1 from node n where n.id = node_id));
        drop policy if exists linkbase_upload_log on upload_log;
        create policy linkbase_upload_log on upload_log for all to {{AppRole}}
          using (exists (select 1 from node n where n.id = node_id))
          with check (exists (select 1 from node n where n.id = node_id));
        drop policy if exists linkbase_upload_content on upload_content;
        create policy linkbase_upload_content on upload_content for all to {{AppRole}}
          using (exists (select 1 from upload_log l where l.id = upload_id))
          with check (exists (select 1 from upload_log l where l.id = upload_id));

        -- A history entry about a record or link is visible only with it: the record, or the link, whose own policy needs both
        -- its ends. One about something since deleted can't be checked, so it is hidden, as HistoryRepository hides it. Entries
        -- about the model or an import point at no record and are filtered in code. Any entry may be added, because a deletion's
        -- is written after the record has gone (with no RETURNING, so the read policy isn't applied to it). With no policy for
        -- them, none is changed or removed.
        drop policy if exists linkbase_change_select on change;
        drop policy if exists linkbase_change_insert on change;
        create policy linkbase_change_select on change for select to {{AppRole}}
          using (case
                   when change.entity_kind in ({{NoRecordKinds}}) then true
                   when change.rel_type is null then exists (select 1 from node n where n.id = change.entity_id)
                   else exists (select 1 from node_link l
                                where l.source_id = change.entity_id and l.rel_type = change.rel_type and l.target_id = change.related_id)
                 end);
        create policy linkbase_change_insert on change for insert to {{AppRole}} with check (true);

        {{PropertyLabelPolicies}}

        alter view graph_nodes set (security_invoker = true);
        alter view graph_edges set (security_invoker = true);

        alter table node enable row level security;
        alter table node_link enable row level security;
        alter table external_ref enable row level security;
        alter table refresh_state enable row level security;
        alter table upload_log enable row level security;
        alter table upload_content enable row level security;
        alter table change enable row level security;
        """;

    private static readonly string DisableScript = """
        alter table change disable row level security;
        drop policy if exists linkbase_change_select on change;
        drop policy if exists linkbase_change_insert on change;
        alter table upload_content disable row level security;
        alter table upload_log disable row level security;
        alter table refresh_state disable row level security;
        drop policy if exists linkbase_upload_content on upload_content;
        drop policy if exists linkbase_upload_log on upload_log;
        drop policy if exists linkbase_refresh_state on refresh_state;
        alter table node_property_label disable row level security;
        drop policy if exists linkbase_npl_select on node_property_label;
        drop policy if exists linkbase_npl_insert on node_property_label;
        drop policy if exists linkbase_npl_update on node_property_label;
        drop policy if exists linkbase_npl_delete on node_property_label;
        alter table external_ref disable row level security;
        alter table node_link disable row level security;
        alter table node disable row level security;
        alter view graph_nodes set (security_invoker = false);
        alter view graph_edges set (security_invoker = false);
        drop policy if exists linkbase_external_ref on external_ref;
        drop policy if exists linkbase_node_link on node_link;
        drop policy if exists linkbase_node on node;
        drop index if exists ix_node_label_any, ix_node_label_all, ix_node_link_label_any, ix_node_link_label_all;
        drop schema if exists linkbase_sec cascade;
        """;
}

// Whether a database has row security on and what its security section says, remembered per connection string and re-read
// every half minute, so a change made by another instance takes effect soon. With security off, a connection opening costs one
// dictionary lookup.
public sealed class RowSecurityState(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private static long _generation;
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    private sealed record Entry(bool Enabled, ModelSecurity? Security, DateTimeOffset Expires, long Generation);

    // A change made here is seen at once by every state in this process.
    public static void Forget() => Interlocked.Increment(ref _generation);

    // Null when row security is off. The connection is the one just opened, still unrestricted.
    public async ValueTask<ModelSecurity?> SecurityAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var key = connection.ConnectionString;
        var now = time.GetUtcNow();
        if (_entries.TryGetValue(key, out var entry) && entry.Expires > now && entry.Generation == Interlocked.Read(ref _generation))
        {
            return entry.Enabled ? entry.Security : null;
        }

        var generation = Interlocked.Read(ref _generation);
        // The security setting is read only once row security is on, so a database that hasn't been migrated yet (no such
        // column) still opens, and the pending migration is reported where it belongs.
        bool enabled;
        ModelSecurity? security = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "select coalesce((select relrowsecurity from pg_class where oid = 'public.node'::regclass), false)";
            enabled = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        }

        if (enabled)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "select security::text from model_setting limit 1";
            security = await command.ExecuteScalarAsync(cancellationToken) is string json ? LabelCodec.FromJson(json) : null;
        }

        _entries[key] = new Entry(enabled, security, now + Lifetime, generation);
        return enabled ? security ?? new ModelSecurity() : null;
    }
}

// Who is asking, resolved against a model's security section. Sign-in will say who; until then it's the configured user.
public interface IViewerResolver
{
    ValueTask<Viewer> ResolveAsync(ModelSecurity security, CancellationToken cancellationToken = default);
}

// Tells the database who is asking, each time a connection opens, and drops the connection to a role that policies bind.
// Postgres resets both when the connection goes back to the pool. Does nothing when row security is off.
public sealed class ViewerConnectionInterceptor(RowSecurityState state, IViewerResolver resolver) : DbConnectionInterceptor
{
    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (connection is not NpgsqlConnection npgsql)
        {
            return;
        }

        if (await state.SecurityAsync(npgsql, cancellationToken) is { } security)
        {
            await Apply(npgsql, await resolver.ResolveAsync(security, cancellationToken), security, cancellationToken);
        }
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        ConnectionOpenedAsync(connection, eventData).GetAwaiter().GetResult();

    // A part the model doesn't use is never checked, so it's given values that always pass: the highest level, and the
    // unrestricted marker. A nobody has -1, which fails a model that uses levels.
    private static async Task Apply(NpgsqlConnection connection, Viewer viewer, ModelSecurity security, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            select set_config('linkbase.level', @level, false), set_config('linkbase.any', @any, false), set_config('linkbase.all', @all, false);
            set role {RowSecurity.AppRole};
            """;
        command.Parameters.AddWithValue("level", (security.HasLevel ? viewer.Level : short.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("any", LabelCodec.ToArrayLiteral([LabelCodec.Everyone, .. viewer.AnyOf]));
        command.Parameters.AddWithValue("all", LabelCodec.ToArrayLiteral(viewer.AllOf));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
