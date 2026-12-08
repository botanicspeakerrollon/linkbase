using System.Globalization;
using System.Text.RegularExpressions;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Core.Refresh;

// The places refreshed values come from, as configuration (Refresh:Sources:<name>), so where a source lives, what key it
// needs, what it is asked and how its answers read are the deployment's and never the model file's. Read when the app starts.
public sealed class RefreshSourceOptions
{
    public const string Http = "http";
    public const string Replay = "replay";

    // Which code asks this source (IRefreshSourceKind.Id). http-json needs no code of your own.
    public string Kind { get; set; } = HttpJsonSourceKind.KindId;

    // Settings for a kind written in code, such as a client id (Refresh:Sources:<name>:Settings). Never secrets.
    public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

    // "http" asks a server. "replay" answers from a file inside the app, for demos with nothing else to run.
    public string Mode { get; set; } = Http;

    // Where an http source lives. The only host calls are made to; a request's path can't change it.
    public string? BaseUrl { get; set; }

    // Lets an http source be on a private network or plain http. Configuration only, so a model file can't ask for it.
    public bool AllowInsecure { get; set; }

    // The most calls a second to this source.
    public double PerSecond { get; set; } = 2;

    // The most calls to this source waiting for an answer at once.
    public int Concurrency { get; set; } = 4;

    public RefreshAuthOptions Auth { get; set; } = new();
    public RefreshReplayOptions ReplayOptions { get; set; } = new();

    // What can be asked of the source, by the name a model file uses.
    public Dictionary<string, RefreshRequestOptions> Requests { get; } = new(StringComparer.OrdinalIgnoreCase);
}

// One request of a source (Refresh:Sources:<name>:Requests:<request>): how to ask, and how to read the answer.
public sealed class RefreshRequestOptions
{
    // The address after the source's BaseUrl. Each {parameter} is replaced with what the model's field gives for it,
    // URL-encoded, so a value can't change the shape of the path.
    public string? Path { get; set; }

    // GET or POST. Left out, it is POST when there is a Body and GET otherwise.
    public string? Method { get; set; }

    // For a POST: the body to send, with the same replacements, JSON-escaped.
    public string? Body { get; set; }

    // Where the value is in the answer: $.a.b, $.items[0].rating or $['odd key']. Must find exactly one value.
    public string? Value { get; set; }

    // Turns the source's words into the field's values, such as up = true. An answer it doesn't list is a failure.
    public Dictionary<string, string> Map { get; } = new(StringComparer.OrdinalIgnoreCase);

    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public string? Pattern { get; set; }
    public List<string> OneOf { get; } = [];

    // "unique" makes an answer with more than one match a failure, for a lookup by name.
    public string? Require { get; set; }

    // Settings that couldn't be read, such as a Min that isn't a number.
    public List<string> Unread { get; } = [];

    internal static RefreshRequestOptions Read(IConfigurationSection section)
    {
        var options = new RefreshRequestOptions
        {
            Path = section["Path"],
            Method = section["Method"],
            Body = section["Body"],
            Value = section["Value"],
            Pattern = section["Pattern"],
            Require = section["Require"],
        };
        foreach (var entry in section.GetSection("Map").GetChildren())
        {
            options.Map[entry.Key] = entry.Value ?? "";
        }

        options.OneOf.AddRange(section.GetSection("OneOf").GetChildren().Select(c => c.Value ?? ""));
        options.Min = Number("Min");
        options.Max = Number("Max");
        return options;

        decimal? Number(string key)
        {
            if (section[key] is not { } text)
            {
                return null;
            }

            if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                return number;
            }

            options.Unread.Add($"{key} isn't a number");
            return null;
        }
    }

    // What is wrong with the request's settings, each as the end of a sentence about it.
    internal IEnumerable<string> Problems()
    {
        foreach (var unread in Unread)
        {
            yield return unread;
        }

        if (string.IsNullOrWhiteSpace(Path))
        {
            yield return "needs a Path, such as /v1/services/{id}/health";
        }

        if (Method is not (null or "GET" or "POST"))
        {
            yield return "has a Method that isn't GET or POST";
        }

        if (Body is not null && Method == "GET")
        {
            yield return "has a Body, which only a POST sends";
        }

        if (!JsonPath.IsValid(Value))
        {
            yield return "needs a Value saying where the value is in the answer, such as $.status or $.data[0].rating";
        }

        if (Pattern is not null && !IsRegex(Pattern))
        {
            yield return "has a Pattern that isn't a valid regular expression";
        }

        if (Min > Max)
        {
            yield return "has a Min that is more than its Max";
        }

        if (Require is not (null or "unique"))
        {
            yield return "has a Require that isn't unique";
        }
    }

    private static bool IsRegex(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

public sealed class RefreshAuthOptions
{
    // none, header, bearer, query or basic.
    public string Scheme { get; set; } = "none";

    // The header or query parameter's name, for header and query.
    public string? Name { get; set; }

    // The name of the configuration key that holds the secret, such as Refresh:Sources:apm:Key. Never the secret itself, so
    // the setting can be shown, and the secret comes from user secrets or the environment.
    public string? Secret { get; set; }
}

public sealed class RefreshReplayOptions
{
    // A CSV file of at_seconds, path, body, relative to the app's folder or the repository.
    public string? File { get; set; }

    // How much faster than real time the script runs, so a demo can show hours in minutes.
    public double Speed { get; set; } = 1;
}

public sealed record RefreshSource(string Name, RefreshSourceOptions Options)
{
    public bool IsReplay => string.Equals(Options.Mode, RefreshSourceOptions.Replay, StringComparison.OrdinalIgnoreCase);
}

public sealed class RefreshSources
{
    private readonly IConfiguration configuration;
    private readonly Dictionary<string, RefreshSource> sources = new(StringComparer.Ordinal);

    public RefreshSources(IConfiguration configuration)
    {
        this.configuration = configuration;
        foreach (var section in configuration.GetSection("Refresh:Sources").GetChildren())
        {
            var options = new RefreshSourceOptions
            {
                Kind = section["Kind"] ?? HttpJsonSourceKind.KindId,
                Mode = section["Mode"] ?? RefreshSourceOptions.Http,
                BaseUrl = section["BaseUrl"],
                AllowInsecure = section.GetValue("AllowInsecure", false),
                PerSecond = section.GetValue("PerSecond", 2d),
                Concurrency = section.GetValue("Concurrency", 4),
            };
            section.GetSection("Auth").Bind(options.Auth);
            section.GetSection("Replay").Bind(options.ReplayOptions);
            foreach (var request in section.GetSection("Requests").GetChildren())
            {
                options.Requests[request.Key] = RefreshRequestOptions.Read(request);
            }

            foreach (var setting in section.GetSection("Settings").GetChildren())
            {
                options.Settings[setting.Key] = setting.Value ?? "";
            }

            sources[section.Key] = new RefreshSource(section.Key, options);
        }
    }

    public IReadOnlyCollection<RefreshSource> All => sources.Values;

    public RefreshSource? Find(string? name) => name is not null && sources.TryGetValue(name, out var source) ? source : null;

    // The request a field's definition names, if its source is configured and has it.
    public RefreshRequestOptions? Request(ModelRefresh refresh) =>
        refresh.Request is { } name ? Find(refresh.Source)?.Options.Requests.GetValueOrDefault(name) : null;

    // Why a field can't be asked for, as sentences: its definition, its source, the code that asks that source, and whatever
    // that code finds wrong, such as a request it doesn't know.
    public IReadOnlyList<string> Problems(ModelRefresh refresh, IEnumerable<IRefreshSourceKind> kinds)
    {
        if (refresh.Unreadable)
        {
            return ["The field's refresh definition can't be read. Load the model again from its file."];
        }

        if (Find(refresh.Source) is not { } source)
        {
            return [$"Source '{refresh.Source}' isn't configured under Refresh:Sources."];
        }

        var problems = new List<string>(Problems(source));
        if (kinds.FirstOrDefault(k => k.Id == source.Options.Kind) is { } kind)
        {
            problems.AddRange(kind.Problems(source, refresh));
        }
        else
        {
            problems.Add($"Source '{source.Name}' has Kind '{source.Options.Kind}', which no code in this app answers to.");
        }

        return problems;
    }

    // Everything configured that decides what a field is answered, as text, so a change to it is noticed.
    public string Fingerprint(ModelRefresh refresh)
    {
        if (Find(refresh.Source) is not { } source)
        {
            return "";
        }

        var request = configuration.GetSection($"Refresh:Sources:{source.Name}:Requests:{refresh.Request}").AsEnumerable(true)
            .Select(p => $"{p.Key}={p.Value}");
        var settings = source.Options.Settings.Select(p => $"{p.Key}={p.Value}");
        return string.Join('\n', new[] { source.Options.Kind }.Concat(settings.Order(StringComparer.Ordinal)).Concat(request.Order(StringComparer.Ordinal)));
    }

    // Settings that don't suit the field but don't stop it being asked: a map to values the field can't hold.
    public IReadOnlyList<string> Warnings(ModelRefresh refresh, FieldType type, IReadOnlyList<string>? options)
    {
        if (Request(refresh) is not { } request)
        {
            return [];
        }

        return request.Map
            .Where(entry => !Fits(entry.Value, type, options))
            .Select(entry => $"Request '{refresh.Request}' of source '{refresh.Source}' maps '{entry.Key}' to '{entry.Value}', which isn't a {type.ToString().ToLowerInvariant()} value for the field.")
            .ToList();
    }

    private static bool Fits(string value, FieldType type, IReadOnlyList<string>? options) => type switch
    {
        FieldType.Boolean => bool.TryParse(value, out _),
        FieldType.Number => decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _),
        FieldType.Choice => FieldValues.MatchChoice(value, options?.ToList() ?? []) is not null,
        _ => value.Length > 0,
    };

    // The secret's value, which is never logged or shown.
    public string? Secret(RefreshSource source) =>
        source.Options.Auth.Secret is { Length: > 0 } key ? configuration[key] : null;

    // What is wrong with a source's configuration, as sentences that never include a secret.
    public IReadOnlyList<string> Problems(RefreshSource source)
    {
        var options = source.Options;
        var problems = new List<string>();
        if (!options.Mode.Equals(RefreshSourceOptions.Http, StringComparison.OrdinalIgnoreCase) && !source.IsReplay)
        {
            problems.Add($"Source '{source.Name}' has Mode '{options.Mode}'. Use http or replay.");
            return problems;
        }

        if (options.PerSecond is <= 0 or > 1000)
        {
            problems.Add($"Source '{source.Name}' has PerSecond {options.PerSecond}. Use more than 0 and at most 1000.");
        }

        if (options.Concurrency is < 1 or > 100)
        {
            problems.Add($"Source '{source.Name}' has Concurrency {options.Concurrency}. Use 1 to 100.");
        }

        if (source.IsReplay)
        {
            if (string.IsNullOrWhiteSpace(options.ReplayOptions.File))
            {
                problems.Add($"Source '{source.Name}' is a replay with no Replay:File.");
            }

            if (options.ReplayOptions.Speed <= 0)
            {
                problems.Add($"Source '{source.Name}' has a Replay:Speed of {options.ReplayOptions.Speed}. Use more than 0.");
            }

            return problems;
        }

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.Query.Length > 0)
        {
            problems.Add($"Source '{source.Name}' needs a BaseUrl that is an http or https address with no query, such as https://api.example.com.");
        }
        else if (url.Scheme == "http" && !options.AllowInsecure)
        {
            problems.Add($"Source '{source.Name}' is plain http. Use https, or set AllowInsecure for a source on your own network.");
        }

        var scheme = options.Auth.Scheme.ToLowerInvariant();
        if (scheme is not ("none" or "header" or "bearer" or "query" or "basic"))
        {
            problems.Add($"Source '{source.Name}' has Auth:Scheme '{options.Auth.Scheme}'. Use none, header, bearer, query or basic.");
        }
        else if (scheme != "none" && string.IsNullOrWhiteSpace(Secret(source)))
        {
            problems.Add($"Source '{source.Name}' uses {scheme} authentication but the configuration key named by Auth:Secret has no value.");
        }

        if (scheme is "header" or "query" && string.IsNullOrWhiteSpace(options.Auth.Name))
        {
            problems.Add($"Source '{source.Name}' uses {scheme} authentication and needs Auth:Name.");
        }

        return problems;
    }
}
