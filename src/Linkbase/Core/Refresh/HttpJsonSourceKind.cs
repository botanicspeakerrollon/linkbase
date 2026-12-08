using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Linkbase.Core.Models;
using Linkbase.Data;

namespace Linkbase.Core.Refresh;

public enum RefreshAnswerKind
{
    // A value, already typed for the field.
    Value,

    // Nothing to ask: the record lacks a value the request needs.
    Skipped,

    // Worth trying again later: a timeout, a refused connection, 429 or a 5xx.
    Transient,

    // Asking again the same way won't help: a 404, another 4xx, or an answer that doesn't read.
    Permanent,
}

public sealed record RefreshAnswer(RefreshAnswerKind Kind, JsonNode? Value, string? Detail, string? SourceUrl, TimeSpan? RetryAfter = null)
{
    // What an HTTP response that isn't a usable answer means, the same for every kind that speaks HTTP. Null for a 200 with a
    // body, which the kind then reads.
    public static RefreshAnswer? Failure(TransportResponse response) => response.Status switch
    {
        0 => new(RefreshAnswerKind.Transient, null, response.Error, response.Url),
        429 or >= 500 => new(RefreshAnswerKind.Transient, null, $"the source answered {response.Status}", response.Url, response.RetryAfter),
        >= 300 and < 400 => new(RefreshAnswerKind.Permanent, null, $"the source answered {response.Status}, a redirect, which isn't followed", response.Url),
        200 when response.Body is not null => null,
        _ => new(RefreshAnswerKind.Permanent, null,
            response.Error ?? (response.Status == 404 ? "the source has nothing for this record (404)" : $"the source answered {response.Status}"), response.Url),
    };
}

// One record's field to ask about: the field's definition, the refresh definition, the source and the record's own values.
public sealed record RefreshRequest(
    FieldDefinition Field, ModelRefresh Definition, RefreshSource Source, string NodeId, string Key, string Name,
    IReadOnlyDictionary<string, string> Values);

// A kind of source: the code that asks it and reads its answers. http-json is driven entirely by settings. Where settings
// aren't enough, implement this, register it in Startup and name it in the source's Kind. Core/Refresh/Examples has a worked
// one, and docs/refresh-sources.md says what an implementation must do.
public interface IRefreshSourceKind
{
    // What a source's Kind setting names.
    string Id { get; }

    // What stops this kind asking for a field, as sentences for whoever configures the app. Never includes a secret.
    IEnumerable<string> Problems(RefreshSource source, ModelRefresh refresh);

    // One record's value, already typed for the field. Never throws for a source that misbehaves: it says how in the answer.
    Task<RefreshAnswer> FetchAsync(RefreshRequest request, CancellationToken cancellationToken);
}

// Asks a source over HTTP (or its replay) for JSON and reads one value out of the answer. See the plan's "http-json".
public sealed class HttpJsonSourceKind(HttpTransport http, ReplayTransport replay) : IRefreshSourceKind
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    public const string KindId = "http-json";

    public string Id => KindId;

    public IEnumerable<string> Problems(RefreshSource source, ModelRefresh refresh)
    {
        if (refresh.Request is not { } name || !source.Options.Requests.TryGetValue(name, out var request))
        {
            yield return $"Source '{source.Name}' has no request '{refresh.Request}' under Refresh:Sources:{source.Name}:Requests.";
            yield break;
        }

        var what = $"Request '{refresh.Request}' of source '{source.Name}'";
        foreach (var problem in request.Problems())
        {
            yield return $"{what} {problem}.";
        }

        var tokens = ModelRefresh.Tokens(request.Path ?? "").Concat(ModelRefresh.Tokens(request.Body ?? "")).Distinct();
        foreach (var token in tokens.Where(t => refresh.With?.ContainsKey(t) != true))
        {
            yield return $"{what} needs {{{token}}}, which the field's \"with\" doesn't give.";
        }
    }

    public async Task<RefreshAnswer> FetchAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        if (request.Source.Options.Requests.GetValueOrDefault(request.Definition.Request ?? "") is not { Path: { } template } asked)
        {
            return new RefreshAnswer(RefreshAnswerKind.Permanent, null, $"the source has no request '{request.Definition.Request}'", null);
        }

        if (Render(template, request, out var missing) is not { } path
            || Render(asked.Body ?? "", request, out missing, json: true) is not { } body)
        {
            return new RefreshAnswer(RefreshAnswerKind.Skipped, null, $"skipped: missing {missing}", null);
        }

        var method = asked.Method ?? (asked.Body is null ? "GET" : "POST");
        IRefreshTransport transport = request.Source.IsReplay ? replay : http;
        var response = await transport.SendAsync(request.Source, method, path, asked.Body is null ? null : body, null, cancellationToken);
        if (RefreshAnswer.Failure(response) is { } failure)
        {
            return failure;
        }

        return Read(request, asked, response.Body!, response.Url);
    }

    // The answer's body as the field's value, or why not. Never repeats the body, which isn't ours to keep.
    internal static RefreshAnswer Read(RefreshRequest request, RefreshRequestOptions rules, string body, string url)
    {
        JsonElement found;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (JsonPath.Find(document.RootElement, rules.Value!) is not { } value)
            {
                return Fail($"the answer has nothing at {rules.Value}", url);
            }

            found = value.Clone();
        }
        catch (JsonException)
        {
            return Fail("the answer isn't JSON", url);
        }

        var many = request.Field.Multiple || request.Field.Type == FieldType.List;
        if (found.ValueKind == JsonValueKind.Array && !many)
        {
            if (found.GetArrayLength() == 0)
            {
                return Fail($"the answer has no value at {rules.Value}", url);
            }

            if (found.GetArrayLength() > 1 && rules.Require == "unique")
            {
                return Fail($"the answer has {found.GetArrayLength()} matches, and this field needs exactly one", url);
            }

            found = found[0];
        }

        var items = found.ValueKind == JsonValueKind.Array && many ? found.EnumerateArray().ToList() : [found];
        var values = new JsonArray();
        foreach (var item in items)
        {
            var one = ReadOne(request, item, rules, out var why);
            if (one is null)
            {
                return Fail(why!, url);
            }

            values.Add(one);
        }

        return new RefreshAnswer(RefreshAnswerKind.Value, many ? values : values[0]?.DeepClone(), null, url);
    }

    private static RefreshAnswer Fail(string detail, string url) => new(RefreshAnswerKind.Permanent, null, detail, url);

    private static JsonValue? ReadOne(RefreshRequest request, JsonElement item, RefreshRequestOptions rules, out string? why)
    {
        why = null;
        if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Undefined)
        {
            why = "the value found isn't a single value";
            return null;
        }

        if (item.ValueKind == JsonValueKind.Null)
        {
            why = "the source answered null";
            return null;
        }

        var text = Text(item);
        if (rules.Map.Count > 0)
        {
            if (!rules.Map.TryGetValue(text, out var mapped))
            {
                // The answer's own word is the source's, not a secret, but it can be long; cut it.
                why = $"the answer '{Clip(text)}' isn't one the request's map lists";
                return null;
            }

            text = mapped;
        }

        if (rules.OneOf is { Count: > 0 } oneOf && !oneOf.Contains(text, StringComparer.OrdinalIgnoreCase))
        {
            why = $"the answer '{Clip(text)}' isn't one of the values allowed";
            return null;
        }

        if (rules.Pattern is { } pattern)
        {
            try
            {
                if (!Regex.IsMatch(text, pattern, RegexOptions.None, RegexTimeout))
                {
                    why = $"the answer '{Clip(text)}' doesn't match the pattern";
                    return null;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                why = "the pattern took too long on the answer";
                return null;
            }
        }

        var field = request.Field;
        switch (field.Type == FieldType.List ? FieldType.Text : field.Type)
        {
            case FieldType.Number:
                if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    why = $"the answer '{Clip(text)}' isn't a number";
                    return null;
                }

                if ((rules.Min is { } min && number < min) || (rules.Max is { } max && number > max))
                {
                    why = $"the answer {number.ToString(CultureInfo.InvariantCulture)} is outside {rules.Min?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {rules.Max?.ToString(CultureInfo.InvariantCulture) ?? "any"}";
                    return null;
                }

                // Dividing by 1.000… drops trailing zeros, so 3.0 and 3 are the same value and 3.0 isn't a change.
                return JsonValue.Create(number / 1.0000000000000000000000000000m);
            case FieldType.Boolean:
                if (!bool.TryParse(text, out var flag))
                {
                    why = $"the answer '{Clip(text)}' isn't true or false (a map can turn the source's words into them)";
                    return null;
                }

                return JsonValue.Create(flag);
            case FieldType.Date:
                var day = text.Length >= 10 ? text[..10] : text;
                if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    why = $"the answer '{Clip(text)}' isn't a date such as 2026-11-06";
                    return null;
                }

                return JsonValue.Create(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case FieldType.Choice:
                if (FieldValues.MatchChoice(text, field.Options ?? []) is not { } option)
                {
                    why = $"the answer '{Clip(text)}' isn't one of the field's options";
                    return null;
                }

                return JsonValue.Create(option);
            case FieldType.Image:
                if (!FieldValues.IsImageUrl(text.Trim()))
                {
                    why = "the answer isn't an http or https image address";
                    return null;
                }

                return JsonValue.Create(text.Trim());
            default:
                if (text.Length is 0 or > 2000)
                {
                    why = "the answer is empty or over 2000 characters";
                    return null;
                }

                return JsonValue.Create(text);
        }
    }

    private static string Text(JsonElement item) => item.ValueKind switch
    {
        JsonValueKind.String => item.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => item.GetRawText(),
    };

    private static string Clip(string text) => text.Length <= 40 ? text : text[..40] + "…";

    // The request's template with each {parameter} replaced by what the field's "with" makes of the record. Null (and what is
    // missing in `missing`) if the record has no value for something a parameter needs, or "with" doesn't give the parameter.
    // In a path each value is URL-encoded, so it can't add a segment or a query; in a body it is JSON-escaped.
    internal static string? Render(string template, RefreshRequest request, out string missing, bool json = false)
    {
        var failed = "";
        var result = Fill(template, parameter =>
        {
            if (request.Definition.With?.GetValueOrDefault(parameter) is not { } given)
            {
                failed = parameter;
                return "";
            }

            var value = Fill(given, token =>
            {
                var own = token switch
                {
                    "key" => request.Key,
                    "id" => request.NodeId,
                    "name" => request.Name,
                    _ => request.Values.GetValueOrDefault(token),
                };
                if (string.IsNullOrEmpty(own))
                {
                    failed = token;
                    return "";
                }

                return own;
            });
            if (value.Length == 0 && failed.Length == 0)
            {
                failed = parameter;
            }

            return json ? JsonEncodedText.Encode(value).ToString() : Uri.EscapeDataString(value);
        });
        missing = failed;
        return failed.Length > 0 ? null : result;
    }

    private static string Fill(string template, Func<string, string> value) =>
        Regex.Replace(template, @"\{([a-z][a-z0-9_]*)\}", match => value(match.Groups[1].Value), RegexOptions.None, RegexTimeout);
}
