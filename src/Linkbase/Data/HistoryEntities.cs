namespace Linkbase.Data;

// The audit trail: what changed, who changed it, when, and why. See docs/history/audit-history-plan.md.

// manual: a person edited something. import: an import was committed or undone, or a model file was loaded. derived: a domain
// module rebuilt records it owns, such as trips. correction: a fix from the corrections file. refresh: a value
// fetched from a configured source on a schedule (Core/Refresh).
public enum JustificationKind { Manual, Import, Derived, Correction, Refresh }

// What a change is to. A node is a record. A link is a record-to-record link, with the source in EntityId and the target in
// RelatedId. A label is a change to who may see a node or link, written the same way. A definition is part of the model: a type, field or relationship. An import batch stands for everything the
// import added or removed, which is not logged row by row.
public enum ChangeEntityKind { Node, Link, ExternalRef, Definition, ImportBatch, Label, PropertyLabel }

public enum ChangeOp { Create, Update, Delete }

// The model's history settings, from its model file: at most one row, and none means both are on. Turning recording off
// stops new entries and keeps the ones already there.
public class ModelSetting
{
    public const int OnlyId = 1;

    public int Id { get; set; } = OnlyId;
    public bool RecordHistory { get; set; } = true;
    public bool RequireReason { get; set; } = true;

    // The kinds of source a person can pick, from the model file. Empty means just Internet.
    public string[] SourceKinds { get; set; } = [];

    // The model file's security section as JSON (the parts, their names and values, where grants come from, and any users
    // written in the file), or null when the model has none. See docs/history/security-design.md.
    public string? Security { get; set; }
}

// The why of a change set. The note is a brief paraphrase, never text copied from a source. The source says where the change
// came from: SourceId identifies it (a web address, a ticket number, a document name), SourceKind says what sort of place that
// is (Internet, or an application in the organisation), and SourceComment is a brief paraphrased remark about it.
public class Justification
{
    public long Id { get; set; }
    public JustificationKind Kind { get; set; }
    public string? Note { get; set; }
    public string? SourceId { get; set; }
    public string? SourceKind { get; set; }
    public string? SourceComment { get; set; }
    public long? ImportBatchId { get; set; }
    public ImportBatch? ImportBatch { get; set; }
    public long UserId { get; set; }
    public AppUser User { get; set; } = null!;

    // Who signed in and made the change: the id the model's security grants name (CurrentUser.Id). Null for a change nobody was
    // identified for, such as one made before sign-in was set up, a model load, or a deployment with no sign-in.
    public string? Actor { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// One intent that was saved together: one edit, one import commit, one trip rebuild. CauseChangeSetId is the change set that
// made a module rebuild what it owns.
public class ChangeSet
{
    public long Id { get; set; }
    public long JustificationId { get; set; }
    public Justification Justification { get; set; } = null!;
    public long? CauseChangeSetId { get; set; }
    public ChangeSet? Cause { get; set; }

    // How many changes it has. With row security on, a viewer reads only those about what they can see, so this is how code
    // tells that part of a change set is hidden from them (Home leaves out its reason, a revert is refused).
    public int ChangeCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// One thing that changed. An update has one row for each field or link attribute that changed, named by FieldKey, with the
// values as text. A create or a delete of a record or link has one row whose value is JSON (name and values, or the link's
// values). A link's RelType and RelatedId say which link. EntityId has no foreign key: a model reload replaces the records,
// and the history of what was there stays.
public class Change
{
    public long Id { get; set; }
    public long ChangeSetId { get; set; }
    public ChangeSet ChangeSet { get; set; } = null!;
    public ChangeEntityKind EntityKind { get; set; }
    public required string EntityId { get; set; }
    public ChangeOp Op { get; set; }
    public string? FieldKey { get; set; }
    public string? RelType { get; set; }
    public string? RelatedId { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
}

// One committed change set, for other systems: what changed, by id, with no values. It's written in the same transaction as
// the change, whether or not the model records history, and a dispatcher hands it to hooks after commit. Ids are in commit
// order, because writing one takes a lock held until commit. See docs/history/change-hooks-plan.md.
public class ChangeEvent
{
    public long Id { get; set; }

    // The change set in the history, or null when the model doesn't record history.
    public long? ChangeSetId { get; set; }
    public ChangeSet? ChangeSet { get; set; }
    public JustificationKind Kind { get; set; }
    public long? ImportBatchId { get; set; }
    public ImportBatch? ImportBatch { get; set; }

    // For derived work, the change set that caused it (null when history is off).
    public long? CauseChangeSetId { get; set; }
    public ChangeSet? Cause { get; set; }

    // JSON: up to ChangeRecorder.EventEntityLimit entries, one per record, link or definition changed.
    public required string Entities { get; set; }

    // How many changed in all. More than Entities lists means there were too many to list.
    public int EntityCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// How far a change hook has got through the change events: the id of the last one it took. Each hook has its own, so a slow or
// broken hook never holds up another. See docs/history/change-hooks-plan.md.
public class HookPosition
{
    public required string HookKey { get; set; }
    public long LastEventId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

// A person's watch on a record: they are told in the app when it, or a link of it, changes. Per user (the id the model's
// security grants name, CurrentUser.Id) and per model. node_id has no foreign key, like external_ref: a deleted record's watches
// are removed by the watch hook once it has reported the deletion. See docs/history/watch-notifications-plan.md.
public class Watch
{
    public long Id { get; set; }
    public required string UserId { get; set; }
    public required string NodeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// One thing that happened to something a person watches, written by the watch hook for every watcher and read back on the
// person's own connection, so row security hides it for a record they can't see. Ids and field keys only, never values.
public class WatchNotification
{
    public long Id { get; set; }
    public required string UserId { get; set; }
    public required string NodeId { get; set; }
    public long ChangeEventId { get; set; }

    // The entity's place in its event, so a repeated delivery of the event adds nothing.
    public int Ordinal { get; set; }

    // "node" when the watched record itself changed, "link" when a link at either end did.
    public required string Kind { get; set; }
    public ChangeOp Op { get; set; }

    // The changed field keys, comma separated. Empty for a link or a create or delete.
    public string Fields { get; set; } = "";
    public string? Rel { get; set; }

    // The other end of a link.
    public string? OtherId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

// One file attached to a record: who attached it, where it went, and the label they chose. node_id is the record it belongs to
// (no foreign key). destination is null when the file was only kept in the database (Upload:Store:Database); the content itself
// is in upload_content, only when that setting is on. See docs/models.md.
public class UploadLog
{
    public long Id { get; set; }
    public required string FileName { get; set; }
    public long SizeBytes { get; set; }
    public string? ContentType { get; set; }
    public string? Destination { get; set; }
    public string? SentBy { get; set; }
    public string? LabelLevel { get; set; }
    public string? LabelAnyOf { get; set; }
    public string? LabelAllOf { get; set; }
    public bool Succeeded { get; set; }
    public string? Detail { get; set; }
    public string? NodeId { get; set; }
    public bool StoredInDatabase { get; set; }
    // What the destination gave back to fetch the file with. Opaque; only the destination reads it.
    public string? Reference { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// The bytes of a file kept in the database, one row per upload_log row with stored_in_database. Read only to serve a download.
public class UploadContent
{
    public long UploadId { get; set; }
    public required byte[] Content { get; set; }
}
