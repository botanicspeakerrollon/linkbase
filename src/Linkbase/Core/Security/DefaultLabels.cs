using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Linkbase.Core.Security;

// The labels a deployment gives new records and links that nothing else labels, from Security:DefaultLabels:<model key>. They
// are configuration, not part of the model file, because the values a label can ask for are the deployment's own: they may come
// from its directory, its API or its sign-in claims.
//
//   Fallback                              every record and link
//   Types:<type>                          records of a type
//   Relationships:<From.TYPE.To or TYPE>  links
//
// Each of Level, AnyOf and AllOf comes from the most specific entry that gives it. Anything misspelt stops the write, because
// a default that is silently ignored leaves a record open to everyone.
public sealed class DefaultLabels(IConfiguration configuration)
{
    public const string Section = "Security:DefaultLabels";

    public ModelDefaultLabels For(string modelKey) => ModelDefaultLabels.Read(configuration.GetSection($"{Section}:{modelKey}"));
}

// Labels ready for an INSERT: by type, by relationship, and for anything neither lists.
public sealed record LabelRows(string Types, string Links, (short Level, string[] Any, string[] All) Other)
{
    public static LabelRows Nothing { get; } = new("[]", "[]", (0, [LabelCodec.Everyone], []));
}

public sealed class ModelDefaultLabels
{
    private const string FallbackKey = "Fallback";
    private const string TypesKey = "Types";
    private const string RelationshipsKey = "Relationships";

    private readonly string _path;
    private readonly ModelLabel? _fallback;
    private readonly Dictionary<string, ModelLabel> _types;
    private readonly Dictionary<string, ModelLabel> _relationships;
    private readonly List<string> _problems;

    private ModelDefaultLabels(string path, ModelLabel? fallback, Dictionary<string, ModelLabel> types, Dictionary<string, ModelLabel> relationships, List<string> problems)
    {
        _path = path;
        _fallback = fallback;
        _types = types;
        _relationships = relationships;
        _problems = problems;
    }

    public static ModelDefaultLabels None { get; } = new("", null, [], [], []);

    // Row security won't let anyone add something they couldn't then see, and a default label can ask for just that.
    public const string RefusedMessage = "Nothing was written. A new record or link would take a default label you don't hold, so you couldn't see it. Ask whoever runs this installation for that access, or about its default labels.";

    public bool Refused(Exception ex) => !IsEmpty
        && (ex as PostgresException ?? (ex as DbUpdateException)?.InnerException as PostgresException) is { SqlState: PostgresErrorCodes.InsufficientPrivilege };

    public bool IsEmpty => _fallback is null && _types.Count == 0 && _relationships.Count == 0 && _problems.Count == 0;

    internal static ModelDefaultLabels Read(IConfigurationSection section)
    {
        var problems = new List<string>();
        ModelLabel? fallback = null;
        var types = new Dictionary<string, ModelLabel>(StringComparer.OrdinalIgnoreCase);
        var relationships = new Dictionary<string, ModelLabel>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in section.GetChildren())
        {
            if (Same(child.Key, FallbackKey))
            {
                fallback = ReadLabel(child, problems);
            }
            else if (Same(child.Key, TypesKey) || Same(child.Key, RelationshipsKey))
            {
                var into = Same(child.Key, TypesKey) ? types : relationships;
                foreach (var entry in child.GetChildren())
                {
                    into[entry.Key] = ReadLabel(entry, problems);
                }
            }
            else
            {
                problems.Add($"{child.Path} isn't a setting. Use {FallbackKey}, {TypesKey} or {RelationshipsKey}.");
            }
        }

        return new ModelDefaultLabels(section.Path, fallback, types, relationships, problems);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static ModelLabel ReadLabel(IConfigurationSection section, List<string> problems)
    {
        string? level = null;
        List<string>? any = null;
        List<string>? all = null;
        foreach (var part in section.GetChildren())
        {
            if (Same(part.Key, "Level") && part.Value is { Length: > 0 } value)
            {
                level = value;
            }
            else if (Same(part.Key, "AnyOf") && Values(part) is { } anyValues)
            {
                any = anyValues;
            }
            else if (Same(part.Key, "AllOf") && Values(part) is { } allValues)
            {
                all = allValues;
            }
            else
            {
                problems.Add($"{part.Path} isn't understood. Give Level one value, and AnyOf and AllOf a list.");
            }
        }

        if (level is null && any is null && all is null)
        {
            problems.Add($"{section.Path} asks for nothing. Give it Level, AnyOf or AllOf, or remove it.");
        }

        return new ModelLabel { Level = level, AnyOf = any, AllOf = all };
    }

    // Null unless it is a list of values: a single value written without brackets would otherwise be read as nothing.
    private static List<string>? Values(IConfigurationSection section)
    {
        var values = section.GetChildren().Select(c => c.Value).ToList();
        return values.Count > 0 && values.All(v => !string.IsNullOrEmpty(v)) ? values!.ToList<string>() : null;
    }

    // Refuses settings that don't fit the model: a type or relationship it doesn't have, a level or value it doesn't allow.
    public void Check(ModelSecurity? security, IEnumerable<string> types, IEnumerable<(string From, string Type, string To)> relationships)
    {
        if (IsEmpty)
        {
            return;
        }

        var problems = new List<string>(_problems);
        if (security is not { Enabled: true })
        {
            problems.Add($"{_path} is set, but the model has no security section.");
        }
        else
        {
            var knownTypes = types.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var knownLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (from, type, to) in relationships)
            {
                knownLinks.Add(type);
                knownLinks.Add($"{from}.{type}.{to}");
            }

            problems.AddRange(_types.Keys.Where(k => !knownTypes.Contains(k)).Select(k => $"{_path}:{TypesKey}:{k} names a type the model doesn't have."));
            problems.AddRange(_relationships.Keys.Where(k => !knownLinks.Contains(k)).Select(k => $"{_path}:{RelationshipsKey}:{k} names a relationship the model doesn't have."));
            if (_fallback is not null)
            {
                security.ValidateLabel($"{_path}:{FallbackKey}", _fallback, null, problems);
            }

            foreach (var (name, label) in _types)
            {
                security.ValidateLabel($"{_path}:{TypesKey}:{name}", label, null, problems);
            }

            foreach (var (name, label) in _relationships)
            {
                security.ValidateLabel($"{_path}:{RelationshipsKey}:{name}", label, null, problems);
            }
        }

        if (problems.Count > 0)
        {
            throw new LinkbaseValidationException($"The default labels are wrong, so nothing was written. {string.Join(" ", problems)}");
        }
    }

    // What a new record of a type takes, or null for nothing.
    public ModelLabel? ForType(string type) => Merge(_types.GetValueOrDefault(type), _fallback);

    // What a new link takes: its exact relationship first, then the relationship's name, then the fallback.
    public ModelLabel? ForRelationship(string from, string type, string to) =>
        Merge(_relationships.GetValueOrDefault($"{from}.{type}.{to}"), Merge(_relationships.GetValueOrDefault(type), _fallback));

    private static ModelLabel? Merge(ModelLabel? first, ModelLabel? second) =>
        first is null ? second
        : second is null ? first
        : new ModelLabel { Level = first.Level ?? second.Level, AnyOf = first.AnyOf ?? second.AnyOf, AllOf = first.AllOf ?? second.AllOf };

    // A label as the label_level, label_any and label_all columns hold it.
    public static (short Level, string[] Any, string[] All) Columns(ModelSecurity security, ModelLabel? label) => (
        (short)Math.Max(0, security.LevelRank(label?.Level)),
        label?.AnyOf is { Count: > 0 } any ? [.. any.Distinct().Order(StringComparer.Ordinal)] : [LabelCodec.Everyone],
        label?.AllOf is { Count: > 0 } all ? [.. all.Distinct().Order(StringComparer.Ordinal)] : []);

    // The model's security section and shape, checked against these settings. Null when there's nothing to apply.
    public async Task<ModelSecurity?> SecurityAsync(LinkbaseDbContext db, CancellationToken cancellationToken)
    {
        if (IsEmpty)
        {
            return null;
        }

        var json = await db.ModelSettings.AsNoTracking().Select(s => s.Security).FirstOrDefaultAsync(cancellationToken);
        var security = LabelCodec.FromJson(json);
        var types = await db.NodeTypes.AsNoTracking().Select(t => t.Name).ToListAsync(cancellationToken);
        var links = await db.LinkDefinitions.AsNoTracking().Select(d => new { d.SourceType, d.RelType, d.TargetType }).ToListAsync(cancellationToken);
        Check(security, types, links.Select(l => (l.SourceType, l.RelType, l.TargetType)));
        return security;
    }

    // The label of every type and relationship the model has, as JSON for jsonb_to_recordset, so that an INSERT written in SQL
    // can set each row's label as it adds it. Empty arrays when there's nothing to apply. Chosen is a label someone picked for
    // this write: each part it gives replaces the default's. Other is for a row whose type or relationship isn't listed, so that
    // it isn't left open to everyone.
    public async Task<LabelRows> RowsAsync(LinkbaseDbContext db, ModelLabel? chosen, CancellationToken cancellationToken)
    {
        var security = await SecurityAsync(db, cancellationToken);
        if (chosen is not null)
        {
            security = await CheckChosenAsync(db, chosen, cancellationToken);
        }

        if (security is null)
        {
            return LabelRows.Nothing;
        }

        var types = (await db.NodeTypes.AsNoTracking().Select(t => t.Name).ToListAsync(cancellationToken)).Select(type =>
        {
            var (level, any, all) = Columns(security, Merge(chosen, ForType(type)));
            return new { type, level, any_values = any, all_values = all };
        });
        var links = (await db.LinkDefinitions.AsNoTracking().Select(d => new { d.SourceType, d.RelType, d.TargetType }).ToListAsync(cancellationToken)).Select(d =>
        {
            var (level, any, all) = Columns(security, Merge(chosen, ForRelationship(d.SourceType, d.RelType, d.TargetType)));
            return new { source_type = d.SourceType, rel_type = d.RelType, target_type = d.TargetType, level, any_values = any, all_values = all };
        });
        return new LabelRows(System.Text.Json.JsonSerializer.Serialize(types), System.Text.Json.JsonSerializer.Serialize(links),
            Columns(security, Merge(chosen, _fallback)));
    }

    // The model's security section, once a label someone chose has been checked against it.
    public static async Task<ModelSecurity> CheckChosenAsync(LinkbaseDbContext db, ModelLabel chosen, CancellationToken cancellationToken)
    {
        var security = LabelCodec.FromJson(await db.ModelSettings.AsNoTracking().Select(s => s.Security).FirstOrDefaultAsync(cancellationToken));
        if (security is not { Enabled: true })
        {
            throw new LinkbaseValidationException("This model has no security section, so there are no labels to set.");
        }

        var problems = new List<string>();
        security.ValidateLabel("The import", chosen, null, problems);
        return problems.Count == 0 ? security : throw new LinkbaseValidationException(string.Join(" ", problems));
    }

    // For a bulk copy, which has no way to join to the defaults as it writes: labels a batch's records and links in the
    // transaction that added them, so no one ever sees them without.
    public async Task ApplyToBatchAsync(LinkbaseDbContext db, NpgsqlConnection connection, NpgsqlTransaction transaction, long batch, CancellationToken cancellationToken)
    {
        if (IsEmpty)
        {
            return;
        }

        var rows = await RowsAsync(db, null, cancellationToken);
        await RunAsync(
            """
            UPDATE node n SET label_level = d.level, label_any = d.any_values, label_all = d.all_values
            FROM jsonb_to_recordset(@labels) AS d(type text, level smallint, any_values text[], all_values text[])
            WHERE n.import_batch_id = @batch AND n.type = d.type
            """, rows.Types);
        await RunAsync(
            """
            UPDATE node_link l SET label_level = d.level, label_any = d.any_values, label_all = d.all_values
            FROM node s, node t,
                 jsonb_to_recordset(@labels) AS d(source_type text, rel_type text, target_type text, level smallint, any_values text[], all_values text[])
            WHERE l.import_batch_id = @batch AND s.id = l.source_id AND t.id = l.target_id
              AND d.source_type = s.type AND d.rel_type = l.rel_type AND d.target_type = t.type
            """, rows.Links);

        async Task RunAsync(string sql, string labels)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
            command.Parameters.Add(new NpgsqlParameter("labels", NpgsqlDbType.Jsonb) { Value = labels });
            command.Parameters.Add(new NpgsqlParameter("batch", NpgsqlDbType.Bigint) { Value = batch });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    // Labels the records and links about to be inserted that have no label of their own. SaveChanges calls this, so every
    // write through Entity Framework gets it; writes in raw SQL have to ask for the labels themselves.
    public async Task StampAsync(LinkbaseDbContext db, CancellationToken cancellationToken)
    {
        if (IsEmpty)
        {
            return;
        }

        var nodes = db.ChangeTracker.Entries<Node>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        var links = db.ChangeTracker.Entries<NodeLink>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        if (nodes.Count == 0 && links.Count == 0 || await SecurityAsync(db, cancellationToken) is not { } security)
        {
            return;
        }

        foreach (var node in nodes.Where(n => Unlabelled(n.LabelLevel, n.LabelAny, n.LabelAll)))
        {
            (node.LabelLevel, node.LabelAny, node.LabelAll) = Columns(security, ForType(node.Type));
        }

        var unlabelled = links.Where(l => Unlabelled(l.LabelLevel, l.LabelAny, l.LabelAll)).ToList();
        if (unlabelled.Count == 0)
        {
            return;
        }

        var types = nodes.ToDictionary(n => n.Id, n => n.Type);
        var others = unlabelled.SelectMany(l => new[] { l.SourceId, l.TargetId }).Where(id => !types.ContainsKey(id)).Distinct().ToList();
        foreach (var other in await db.Nodes.AsNoTracking().Where(n => others.Contains(n.Id)).Select(n => new { n.Id, n.Type }).ToListAsync(cancellationToken))
        {
            types[other.Id] = other.Type;
        }

        foreach (var link in unlabelled)
        {
            var label = ForRelationship(types.GetValueOrDefault(link.SourceId, ""), link.RelType, types.GetValueOrDefault(link.TargetId, ""));
            (link.LabelLevel, link.LabelAny, link.LabelAll) = Columns(security, label);
        }
    }

    private static bool Unlabelled(short level, string[] any, string[] all) =>
        level == 0 && all.Length == 0 && any is [LabelCodec.Everyone];
}
