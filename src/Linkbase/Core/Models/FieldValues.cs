namespace Linkbase.Core.Models;

// Rules for field values that more than one place applies: the edit form, the CSV import and Explore.
public static class FieldValues
{
    // The most options a choice field can have. More than this is a list of values, not a choice.
    public const int MaxOptions = 50;

    // The option a value means, ignoring case, in the option's own spelling. Null when it isn't one of them.
    public static string? MatchChoice(string text, IReadOnlyList<string> options) =>
        options.FirstOrDefault(o => string.Equals(o, text.Trim(), StringComparison.OrdinalIgnoreCase));

    // What separates a list field's values in a CSV cell, such as "Stanage|Stanage Edge".
    public const char ListSeparator = '|';

    // A list field's values: each one trimmed, without empty ones or repeats, in the order given.
    public static List<string> SplitList(string text, params char[] separators) =>
        text.Split(separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    // The longest an image address may be.
    public const int MaxImageUrl = 2000;

    // An image field holds an address the browser loads: a full http or https one, or a path on this app's own site, such as
    // /img/logo.svg. Nothing else (no javascript:, data: or file: addresses) is kept, so a value can't be made to run anything.
    public static bool IsImageUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxImageUrl || text.Any(char.IsWhiteSpace) || text.Any(char.IsControl))
        {
            return false;
        }

        return text.StartsWith('/') && !text.StartsWith("//", StringComparison.Ordinal) && !text.Contains('\\')
            || Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host);
    }

    // Options in a readable list for messages, such as "lead, second or top rope".
    public static string Listed(IReadOnlyList<string> options) => options.Count switch
    {
        0 => "nothing",
        1 => options[0],
        _ => $"{string.Join(", ", options.Take(options.Count - 1))} or {options[^1]}",
    };
}
