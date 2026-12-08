using System.Text.Json;

namespace Linkbase.Core.Refresh;

// A small reader for the paths a refresh definition uses to find the value in an answer: $.a.b, $.items[0].rating and
// $['odd key']. It has no wildcards or filters, so a path finds one value or none, which is what a refresh needs. It is
// written here, not taken from a package, so there is nothing to keep up to date for four forms of path.
public static class JsonPath
{
    public static bool IsValid(string? path) => path is not null && Parse(path) is not null;

    // The value the path finds, or null if the path finds nothing. Throws FormatException for a path that isn't one.
    public static JsonElement? Find(JsonElement root, string path)
    {
        var steps = Parse(path) ?? throw new FormatException($"'{path}' isn't a path such as $.status or $.items[0].rating.");
        var current = root;
        foreach (var step in steps)
        {
            if (step.Index is { } index)
            {
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                {
                    return null;
                }

                current = current[index];
            }
            else
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(step.Name!, out var next))
                {
                    return null;
                }

                current = next;
            }
        }

        return current;
    }

    private readonly record struct Step(string? Name, int? Index);

    private static List<Step>? Parse(string path)
    {
        if (path.Length == 0 || path.Length > 200 || path[0] != '$')
        {
            return null;
        }

        var steps = new List<Step>();
        var i = 1;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                var start = ++i;
                while (i < path.Length && path[i] is not ('.' or '['))
                {
                    i++;
                }

                if (i == start)
                {
                    return null;
                }

                steps.Add(new Step(path[start..i], null));
            }
            else if (path[i] == '[')
            {
                var close = path.IndexOf(']', i);
                if (close < 0)
                {
                    return null;
                }

                var inner = path[(i + 1)..close];
                if (inner.Length >= 2 && inner[0] == '\'' && inner[^1] == '\'')
                {
                    steps.Add(new Step(inner[1..^1], null));
                }
                else if (int.TryParse(inner, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                {
                    steps.Add(new Step(null, index));
                }
                else
                {
                    return null;
                }

                i = close + 1;
            }
            else
            {
                return null;
            }
        }

        return steps;
    }
}
