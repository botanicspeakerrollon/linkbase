namespace Linkbase.Data;

// Where an import batch or an external id came from, kept as text in their source columns. These are the core's own. A domain
// names its own (IDomainModule.SourceNames), and the core never needs to know them: to it a source is only text to show.
public static class DataSources
{
    // A CSV file (Core/CsvImport).
    public const string Csv = "csv";

    // Text read by the language model (Core/Extraction).
    public const string Ai = "ai";

    // The names people see.
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        [Csv] = "CSV",
        [Ai] = "AI extraction",
    };
}
