namespace Linkbase.Data;

// How the last check of a record's refreshed field went. Pending is a record that hasn't been asked yet.
public enum RefreshStatus { Pending, Ok, Skipped, Failed, Blocked }

// When a record's refreshed field is next due, and how the last check went. One row per record and field, made when the
// runner first sees the record. The due query reads only this table, so it stays quick however many records there are.
public class RefreshState
{
    public required string NodeId { get; set; }
    public required string FieldKey { get; set; }

    // The next slot. While a check is running it is pushed out by a short lease, so another instance leaves the row alone and a
    // crashed one's rows come due again.
    public DateTimeOffset NextDueAt { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    // When the value last differed from the one before it.
    public DateTimeOffset? LastChangedAt { get; set; }

    public RefreshStatus Status { get; set; }

    // A sentence on why the last check failed or was skipped. Never holds a secret or the answer's body.
    public string? Detail { get; set; }

    // Failures in a row, which set the back-off. Cleared by an answer.
    public int Failures { get; set; }

    // The address the last answer came from, without the query string.
    public string? SourceUrl { get; set; }
}

// The definition the rows of a field were slotted for, as a hash. When the model file's definition changes, the runner sees the
// hash differ and moves each row to its next slot under the new definition, not all to now.
public class RefreshDefinitionState
{
    public required string NodeTypeName { get; set; }
    public required string FieldKey { get; set; }
    public required string Hash { get; set; }
    public DateTimeOffset AppliedAt { get; set; }
}
