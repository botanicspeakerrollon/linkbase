using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Linkbase.Core.Models;
using Linkbase.Data;

namespace Linkbase.Core.Refresh;

// A field's refresh definition, as written in a model file: which request of which configured source gives the field's value,
// what of the record to ask about, how often and in what hours. What kind of source it is, how the request is made and its
// answer read belong to the source, in configuration and, where that isn't enough, in code (IRefreshSourceKind). See docs/models.md.
public sealed partial class ModelRefresh
{
    // How often a record's value is asked for: a number and m, h or d, such as 1m, 6h or 1d. At least a minute.
    public string? Every { get; init; }

    // The hours calls are made in, in the app's time zone (Time:Zone). Asking is spread through it. Leave it out for any time.
    public RefreshWindowSpec? Window { get; init; }

    // The name of a source in configuration (Refresh:Sources:<name>). Where it lives, and any key, are not in the model file.
    public string? Source { get; init; }

    // The name of one of that source's requests (Refresh:Sources:<name>:Requests:<request>).
    public string? Request { get; init; }

    // What the record gives the request: each {parameter} of the request, and its value for a record, made from {key}, {name},
    // {id} and the type's fields, such as { "id": "{key}" }.
    public IReadOnlyDictionary<string, string>? With { get; init; }

    // Only records whose own field has this value are asked about, so a type can be refreshed for some of its records.
    public RefreshSelectSpec? Select { get; init; }

    // Keys a definition doesn't have, such as the "response" an earlier format kept here. Reported, never passed over.
    [System.Text.Json.Serialization.JsonExtensionData]
    public IDictionary<string, JsonElement>? Others { get; set; }

    // Set when the stored definition can't be read, such as one a version with another format wrote. Never in a model file.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Unreadable { get; private init; }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    // The definition as it is kept in field_definition.refresh, and read back by the runner.
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ModelRefresh? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ModelRefresh>(json, Json);
        }
        catch (JsonException)
        {
            return new ModelRefresh { Unreadable = true };
        }
    }

    // Changes when anything that decides when or how a record is asked changes, which is when records are slotted again.
    // `source` is the source's side of it (RefreshSources.Fingerprint), so correcting that in configuration counts too.
    public string Hash(string source = "") => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ToJson() + source)))[..16];

    public TimeSpan? EveryTime => ParseEvery(Every);

    public RefreshWindow? ToWindow() => Window is { } w && w.TryTimes(out var from, out var to) ? new RefreshWindow(from, to) : null;

    public static TimeSpan? ParseEvery(string? text)
    {
        var match = EveryPattern().Match(text?.Trim() ?? "");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
        {
            return null;
        }

        return match.Groups[2].Value switch
        {
            "m" => TimeSpan.FromMinutes(number),
            "h" => TimeSpan.FromHours(number),
            _ => TimeSpan.FromDays(number),
        };
    }

    // What is wrong with the definition, as sentences for the model's author. `fields` are the type's fields.
    public IReadOnlyList<string> Problems(string what, ModelField field, IReadOnlyList<ModelField> fields)
    {
        var problems = new List<string>();
        if (field.Owner is not null)
        {
            problems.Add($"{what} can't be refreshed: a field a domain module keeps is written by that module.");
        }

        foreach (var key in Others?.Keys ?? [])
        {
            problems.Add($"{what}'s refresh has \"{key}\", which isn't one of its keys. How a source is asked and its answer read are set under Refresh:Sources in configuration.");
        }

        var every = EveryTime;
        if (every is null)
        {
            problems.Add($"{what}'s refresh needs \"every\" as a number and m, h or d, such as \"30m\" or \"1d\".");
        }
        else if (every < TimeSpan.FromMinutes(1))
        {
            problems.Add($"{what}'s refresh \"every\" is at least 1m.");
        }

        if (Window is { } window)
        {
            if (!window.TryTimes(out var from, out var to))
            {
                problems.Add($"{what}'s refresh window needs \"from\" and \"to\" as HH:mm, such as \"22:00\" and \"06:00\".");
            }
            else if (from == to)
            {
                problems.Add($"{what}'s refresh window starts and ends at the same time. Leave the window out to ask at any time.");
            }

            if (every is { } e && (e < TimeSpan.FromDays(1) || e.Ticks % TimeSpan.TicksPerDay != 0))
            {
                problems.Add($"{what}'s refresh has a window, so \"every\" has to be a whole number of days, such as \"1d\" or \"7d\".");
            }
        }

        if (string.IsNullOrWhiteSpace(Source))
        {
            problems.Add($"{what}'s refresh needs a \"source\", the name of one in the Refresh:Sources configuration.");
        }

        if (string.IsNullOrWhiteSpace(Request))
        {
            problems.Add($"{what}'s refresh needs a \"request\", the name of one of the source's requests.");
        }

        foreach (var (parameter, template) in With ?? new Dictionary<string, string>())
        {
            if (!ParameterPattern().IsMatch(parameter))
            {
                problems.Add($"{what}'s refresh \"with\" names '{parameter}'. A parameter is lower-case letters, digits and underscores, starting with a letter.");
            }

            foreach (var token in Tokens(template ?? "").Distinct())
            {
                if (token is "key" or "name" or "id")
                {
                    continue;
                }

                if (fields.All(f => f.Key != token))
                {
                    problems.Add($"{what}'s refresh uses {{{token}}} in \"with\", which isn't {{key}}, {{name}}, {{id}} or a field of the type.");
                }
                else if (token == field.Key)
                {
                    problems.Add($"{what}'s refresh uses its own field {{{token}}} in \"with\".");
                }
            }
        }

        if (Select is { } select)
        {
            if (string.IsNullOrWhiteSpace(select.Field) || fields.All(f => f.Key != select.Field))
            {
                problems.Add($"{what}'s refresh selects on '{select.Field}', which isn't a field of the type.");
            }
            else if (select.Field == field.Key)
            {
                problems.Add($"{what}'s refresh selects on its own field.");
            }
        }

        return problems;
    }

    // The names in {braces} of a template.
    public static IEnumerable<string> Tokens(string template) =>
        TokenPattern().Matches(template).Select(m => m.Groups[1].Value);

    [GeneratedRegex(@"^(\d{1,5})([mhd])$")]
    private static partial Regex EveryPattern();

    [GeneratedRegex(@"\{([a-z][a-z0-9_]*)\}")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex ParameterPattern();
}

public sealed class RefreshWindowSpec
{
    public string? From { get; init; }
    public string? To { get; init; }

    public bool TryTimes(out TimeOnly from, out TimeOnly to)
    {
        from = default;
        to = default;
        return From is not null && To is not null
            && TimeOnly.TryParseExact(From.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out from)
            && TimeOnly.TryParseExact(To.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out to);
    }
}

public sealed class RefreshSelectSpec
{
    public string? Field { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("equals")]
    public string? Value { get; init; }
}
