using System.Text.Json;
using System.Text.Json.Nodes;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Linkbase.Core.Staging;

// A field an import adds to a type. Options are a choice field's values.
public sealed record StagedField(string Type, string Key, FieldType FieldType, IReadOnlyList<string> Options);

public sealed record StagedRelationship(string FromType, string RelType, string ToType);

// What an import adds to the model itself, as if the model file had it: types, fields and relationships. Committing adds
// what isn't there yet, and undoing takes away what committing added, once nothing is left of it.
public sealed record ModelChanges(IReadOnlyList<string> Types, IReadOnlyList<StagedField> Fields, IReadOnlyList<StagedRelationship> Relationships)
{
    public static readonly ModelChanges None = new([], [], []);
}

// A record an import would add. Id is the node's id, such as supplier:s1.
public sealed record StagedRecord(string Type, string Key, string Name, string Props)
{
    public string Id => $"{Type.ToLowerInvariant()}:{Key}";
}

// A link an import would add, between two nodes by id. Props are the link's attribute values as JSON, such as a role. The
// same two nodes can be linked again when the values differ.
public sealed record StagedLink(string SourceType, string RelType, string SourceId, string TargetType, string TargetId, string Props = "{}");

// Where a record was read from: the id it has at that source and the source's address, kept as an external ref when the
// import is committed. NodeId is a record that is staged or already there.
public sealed record StagedRef(string NodeId, string Type, string ExternalId, string Url);

// Who is importing and what, never the file's contents. AlreadyThere and Skipped only count what was left out, so a review
// can say so.
public sealed record StagingRequest(DataSource Source, string File, string What, ModelChanges Model, int AlreadyThere, int Skipped, IReadOnlyList<string> Notes)
{
    public StagingRequest(DataSource source, string file, string what, ModelChanges model)
        : this(source, file, what, model, 0, 0, [])
    {
    }

    public IReadOnlyList<StagedRef> Refs { get; init; } = [];

    // Records staged whose key is already there are updated with the staged values, rather than skipped. Updating is how many
    // of the staged records are of that kind. Only fields the import has a value for change, and each change is logged, so it
    // can be put back.
    public bool UpdateExisting { get; init; }

    public int Updating { get; init; }

    // Whether links already there, with different values, are updated too when UpdateExisting is set. A text import changes
    // records only, so it turns this off.
    public bool UpdateLinks { get; init; } = true;
}

public sealed record StagedBatch(
    long Id, DataSource Source, string File, string What, ImportStatus Status, int Records, int Links, int Included, int AlreadyThere, int Skipped,
    IReadOnlyList<string> Notes, int Added, DateTimeOffset At)
{
    public int Items => Records + Links;

    // How many of the records would update one that is already there. Counted when the import was staged.
    public int Updating { get; init; }

    // The label everything the import adds is to take, or null for the deployment's defaults.
    public Security.LabelValue? Label { get; init; }
}

// For a link, Type is its source's type and TargetType its target's.
public sealed record StagedRow(long Id, StagedKind Kind, string Type, string Title, string Detail, bool Included)
{
    public string? TargetType { get; init; }

    // The record is already there, and committing changes it. Detail says how.
    public bool Updating { get; init; }
}

public sealed record StagedPage(int Total, IReadOnlyList<StagedRow> Rows);

public sealed record StagedCommit(long BatchId, int Records, int Links)
{
    public int Added => Records + Links;

    // Records that were already there and changed.
    public int Updated { get; init; }
}

// What undoing removed. Kept says what stayed and why: a record edited since the import, or one that something else now
// depends on. The import can be undone again once those are dealt with.
public sealed record StagedUndo(int Records, int Links, IReadOnlyList<string> Kept)
{
    public bool Complete => Kept.Count == 0;

    // Records that were already there, put back to the values they had before the import changed them.
    public int Reverted { get; init; }
}
