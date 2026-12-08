namespace Linkbase.Data;

// Stored as snake_case strings (see SnakeCaseEnumConverter): ImportStatus.Committed is "committed". A domain's own
// vocabularies live with the domain.


public enum ImportStatus { Pending, Staged, Committed, Undone, Failed }


// What a saved view reopens: the Explore page, or one type's record list.
public enum SavedViewKind { Explore, List }
