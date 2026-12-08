using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Linkbase.Core.Extraction;

namespace Linkbase.Core.Refresh;

// What a source answered. Status 0 is no answer at all (a timeout or a refused connection), with the reason in Error.
public sealed record TransportResponse(int Status, string? Body, TimeSpan? RetryAfter, string Url, string? Error = null);

// Sends one request to a source. The http-json kind builds the request the same way for every transport, so a replay exercises
// the templates, the response path and the checks, and differs only in where the answer comes from.
public interface IRefreshTransport
{
    // `headers` are added after the source's own authentication, for a kind that signs in itself; an Authorization among
    // them replaces the configured one.
    Task<TransportResponse> SendAsync(
        RefreshSource source, string method, string path, string? body, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken);
}

// Calls a server. Addresses inside private networks are refused unless the source says AllowInsecure, redirects aren't
// followed (so a source can't send the app to another host with the key), the wait is 10 seconds and the answer 1 MB.
public sealed class HttpTransport(IHttpClientFactory clients, RefreshSources sources) : IRefreshTransport
{
    public const string ClientName = "refresh";
    public const string InsecureClientName = "refresh-insecure";
    public const int MaxBytes = 1024 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<TransportResponse> SendAsync(
        RefreshSource source, string method, string path, string? body, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        var options = source.Options;
        var shown = options.BaseUrl ?? "";
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUrl))
        {
            return new TransportResponse(0, null, null, shown, "the source has no usable BaseUrl");
        }

        // The path has to stay on the base host: a value that starts with // or an @ would otherwise change where it goes.
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || !Uri.TryCreate(baseUrl, path, out var url)
            || !SameHost(baseUrl, url))
        {
            return new TransportResponse(0, null, null, shown, "the request path would leave the source's host");
        }

        shown = url.GetLeftPart(UriPartial.Path);
        var auth = options.Auth;
        var scheme = auth.Scheme.ToLowerInvariant();
        var secret = scheme == "none" ? null : sources.Secret(source);
        if (scheme == "query" && secret is not null && auth.Name is not null)
        {
            url = new UriBuilder(url) { Query = (url.Query.Length > 1 ? url.Query[1..] + "&" : "") + Uri.EscapeDataString(auth.Name) + "=" + Uri.EscapeDataString(secret) }.Uri;
        }

        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("Linkbase-refresh");
        if (secret is not null)
        {
            switch (scheme)
            {
                case "header" when auth.Name is { Length: > 0 }:
                    request.Headers.TryAddWithoutValidation(auth.Name, secret);
                    break;
                case "bearer":
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                    break;
                case "basic":
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)));
                    break;
            }
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            using var client = clients.CreateClient(options.AllowInsecure ? InsecureClientName : ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var retry = response.Headers.RetryAfter is { } after
                ? after.Delta ?? (after.Date is { } date ? date - DateTimeOffset.UtcNow : null)
                : null;
            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                return new TransportResponse((int)response.StatusCode, null, retry, shown, "the answer is over 1 MB");
            }

            var text = await ReadLimitedAsync(await response.Content.ReadAsStreamAsync(timeout.Token), timeout.Token);
            return text is null
                ? new TransportResponse((int)response.StatusCode, null, retry, shown, "the answer is over 1 MB")
                : new TransportResponse((int)response.StatusCode, text, retry, shown);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TransportResponse(0, null, null, shown, "no answer within 10 seconds");
        }
        catch (HttpRequestException e)
        {
            // The message of a connection error can include the address, which is the source's own and holds no secret.
            return new TransportResponse(0, null, null, shown, "couldn't connect: " + e.Message);
        }
    }

    private static bool SameHost(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.Ordinal) && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    private static async Task<string?> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // The handler for sources that need the public-address check, and the one for those that set AllowInsecure.
    public static SocketsHttpHandler Handler(bool allowPrivate) => allowPrivate
        ? new SocketsHttpHandler { AllowAutoRedirect = false }
        : new SocketsHttpHandler { AllowAutoRedirect = false, ConnectCallback = PublicAddress.ConnectAsync };
}

// Answers from a script in a file, as if a server had: `at_seconds,path,body`, each row saying what a request for that path
// answers from that many seconds after the app started. The state of a path is its last row at or before now, the script
// loops when it ends, and a path with no row yet is a 404. The clock is the app's TimeProvider so tests control it.
public sealed class ReplayTransport(TimeProvider time, Func<string, string> resolvePath) : IRefreshTransport
{
    private readonly DateTimeOffset started = time.GetUtcNow();
    private readonly Dictionary<string, Script> scripts = [];

    public Task<TransportResponse> SendAsync(
        RefreshSource source, string method, string path, string? body, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        var file = source.Options.ReplayOptions.File ?? "";
        Script script;
        lock (scripts)
        {
            if (!scripts.TryGetValue(source.Name, out script!))
            {
                try
                {
                    scripts[source.Name] = script = Script.Load(resolvePath(file));
                }
                catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
                {
                    return Task.FromResult(new TransportResponse(0, null, null, "replay:" + file, "the replay file can't be read: " + e.Message));
                }
            }
        }

        var elapsed = (time.GetUtcNow() - started).TotalSeconds * Math.Max(source.Options.ReplayOptions.Speed, 0.0001);
        var answer = script.At(path, elapsed);
        return Task.FromResult(answer is null
            ? new TransportResponse(404, "{\"error\":\"not found\"}", null, "replay:" + path)
            : new TransportResponse(200, answer, null, "replay:" + path));
    }

    private sealed class Script
    {
        private readonly Dictionary<string, (double At, string Body)[]> byPath;
        private readonly double period;

        private Script(Dictionary<string, (double, string)[]> byPath, double period)
        {
            this.byPath = byPath;
            this.period = period;
        }

        public string? At(string path, double elapsed)
        {
            if (!byPath.TryGetValue(path, out var rows))
            {
                return null;
            }

            var now = elapsed % period;
            var low = 0;
            var high = rows.Length - 1;
            string? found = null;
            while (low <= high)
            {
                var mid = (low + high) / 2;
                if (rows[mid].At <= now)
                {
                    found = rows[mid].Body;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return found;
        }

        public static Script Load(string file)
        {
            var records = Csv(File.ReadAllText(file));
            if (records.Count == 0 || records[0].Count < 3 || records[0][0] != "at_seconds" || records[0][1] != "path" || records[0][2] != "body")
            {
                throw new FormatException("the first line has to be at_seconds,path,body");
            }

            var rows = new Dictionary<string, List<(double At, string Body)>>();
            double last = 0;
            for (var i = 1; i < records.Count; i++)
            {
                var r = records[i];
                if (r.Count < 3 || !double.TryParse(r[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var at) || at < 0)
                {
                    throw new FormatException($"line {i + 1} needs at_seconds, path and body");
                }

                if (!rows.TryGetValue(r[1], out var list))
                {
                    rows[r[1]] = list = [];
                }

                list.Add((at, r[2]));
                last = Math.Max(last, at);
            }

            // Past the last row the script starts again after a short quiet, so a demo left running doesn't go still.
            return new Script(rows.ToDictionary(p => p.Key, p => p.Value.OrderBy(r => r.At).ToArray()), last + 10);
        }

        // RFC 4180 enough for this file: quoted fields with "" for a quote, and commas or line breaks inside quotes.
        private static List<List<string>> Csv(string text)
        {
            var records = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            var quoted = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        quoted = false;
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else if (c == '"')
                {
                    quoted = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c is '\r' or '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    row.Add(field.ToString());
                    field.Clear();
                    if (row.Count > 1 || row[0].Length > 0)
                    {
                        records.Add(row);
                    }

                    row = [];
                }
                else
                {
                    field.Append(c);
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                records.Add(row);
            }

            return records;
        }
    }
}
