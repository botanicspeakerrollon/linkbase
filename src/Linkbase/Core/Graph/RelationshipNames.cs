namespace Linkbase.Core.Graph;

// How a relationship reads from one end. A link is stored once, as REL from its source to its target; a relationship can
// also name what it's called from the target's end (WORKS_FOR is EMPLOYS), which only changes what's shown.
public static class RelationshipNames
{
    // Read from the source: "WORKS_FOR →". Read from the target: "EMPLOYS →" when it has an inverse name, else "← WORKS_FOR".
    // A relationship that is its own inverse reads the same from both ends: "MARRIED_TO ↔".
    public static string Text(string relType, bool outgoing, string? inverse) =>
        inverse == relType ? $"{relType} ↔"
        : outgoing ? $"{relType} →"
        : inverse is not null ? $"{inverse} →"
        : $"← {relType}";

    // The name a link has from this end: the stored name going out, the inverse (if it has one) coming in.
    public static string Name(string relType, bool outgoing, string? inverse) =>
        outgoing ? relType : inverse ?? relType;

    public static string? InverseOf(IReadOnlyDictionary<string, string> inverses, string relType) =>
        inverses.TryGetValue(relType, out var inverse) ? inverse : null;
}
