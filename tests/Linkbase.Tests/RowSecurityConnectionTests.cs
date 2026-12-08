using System.Text.RegularExpressions;
using Linkbase.Core;

namespace Linkbase.Tests;

// Row security reaches a connection through an Entity Framework interceptor, which only runs when Entity Framework opens it.
// Code that opens one itself runs as the database owner and sees everything, so every place that does is listed here.
public sealed class RowSecurityConnectionTests
{
    private static readonly string[] OwnerOnPurpose =
    [
        "GenericAscentImportService.cs", // command line only
        "ModelCreator.cs",               // drops a database, from the server's own database
        "ModelLoader.cs",                // command line only
        "ModelSetup.cs",                 // creates databases
    ];

    private static IEnumerable<(string File, string Text)> Source() =>
        Directory.EnumerateFiles(Path.GetDirectoryName(RepoPaths.Resolve("src/Linkbase/Startup.cs"))!, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "Migrations"))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    [Fact]
    public void Only_the_listed_places_open_a_database_connection_themselves()
    {
        var found = Source()
            .Where(f => Regex.IsMatch(f.Text, @"[Cc]onnection\w*(\(\))?\s*\.\s*Open(Async)?\s*\("))
            .Select(f => f.File)
            .Order(StringComparer.Ordinal);

        Assert.Equal(OwnerOnPurpose, found);
    }

    [Fact]
    public void The_command_line_only_writers_are_not_used_by_pages_or_endpoints()
    {
        var users = Source()
            .Where(f => f.File.EndsWith(".razor", StringComparison.Ordinal) || f.File.EndsWith(".razor.cs", StringComparison.Ordinal) || f.File.Contains("Endpoint", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(f.Text, @"\b(ModelLoader|GenericAscentImportService)\b"))
            .Select(f => f.File);

        Assert.Empty(users);
    }
}
