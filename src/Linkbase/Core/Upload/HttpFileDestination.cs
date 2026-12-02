using Linkbase.Core.Security;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Linkbase.Core.Upload;

// The example destination: POSTs the file as multipart/form-data to the address in Upload:Url. Copy it to send somewhere else.
//
//   Upload:Url          where to POST. With none, this destination isn't registered.
//   Upload:Name         what people see (default "Upload address").
//   Upload:TokenName    the NAME of a setting or environment variable holding a bearer token (the token itself is never in a
//                       committed file). Left out, no Authorization header is sent.
//   Upload:LabelHeaders when true (the default) the label goes in X-Linkbase-Label-* headers as well as a "label" JSON part.
//
// The answer to a send may say where the file now is (Location header, or JSON {"url":...}); that is kept so the file can be fetched from a record.
// The request carries the part "file", the part "label" (JSON, only when there is a label) and the part "meta" (JSON: model,
// sender and the record the file is attached to, if any). The address is checked as for page fetching: private network addresses are refused unless Extraction:AllowPrivateAddresses.
public sealed class HttpFileDestination(HttpClient client, IConfiguration configuration) : IFileDestination
{
    public const string ClientName = "file-destination";

    public string Id => "http";
    public string Name => configuration["Upload:Name"] is { Length: > 0 } name ? name : "Upload address";

    public async Task<UploadResult> SendAsync(UploadRequest request, CancellationToken cancellationToken)
    {
        var url = configuration["Upload:Url"];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return new UploadResult(false, "Upload:Url isn't an http or https address.");
        }

        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(request.Content);
        file.Headers.ContentType = MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ? type : new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", request.FileName);
        content.Add(new StringContent(JsonSerializer.Serialize(new { model = request.Model, sentBy = request.SentBy, record = request.AttachedTo }), System.Text.Encoding.UTF8, "application/json"), "meta");

        using var message = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
        if (request.Label is { } label)
        {
            content.Add(new StringContent(JsonSerializer.Serialize(new { level = label.Level, anyOf = label.AnyOf, allOf = label.AllOf }), System.Text.Encoding.UTF8, "application/json"), "label");
            if (configuration.GetValue("Upload:LabelHeaders", true))
            {
                AddHeaders(message, label);
            }
        }

        if (configuration["Upload:TokenName"] is { Length: > 0 } tokenName && configuration[tokenName] is { Length: > 0 } token)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new UploadResult(false, $"The address answered {(int)response.StatusCode}.");
        }

        return new UploadResult(true, $"{(int)response.StatusCode}", await ReferenceAsync(response, cancellationToken));
    }

    // Where the file can be fetched again: the Location header, or a JSON answer with a "url" (or "id") property. Either may be
    // relative to Upload:Url. With neither, the file is listed but can't be fetched.
    private static async Task<string?> ReferenceAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Headers.Location is { } location)
        {
            return location.ToString();
        }

        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (text.Length is 0 or > 4096 || text[0] != '{')
            {
                return null;
            }

            using var json = JsonDocument.Parse(text);
            foreach (var name in new[] { "url", "id" })
            {
                if (json.RootElement.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    return value.ToString() is { Length: > 0 and <= 500 } found ? found : null;
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    // GETs the reference with the same token. It must be on the same server as Upload:Url, so a reference can't make this app
    // call somewhere else, and a file bigger than maxBytes is refused.
    public async Task<FetchedFile?> FetchAsync(string reference, int maxBytes, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(configuration["Upload:Url"], UriKind.Absolute, out var baseUri)
            || !Uri.TryCreate(baseUri, reference, out var uri)
            || uri.GetLeftPart(UriPartial.Authority) != baseUri.GetLeftPart(UriPartial.Authority))
        {
            return null;
        }

        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        if (configuration["Upload:TokenName"] is { Length: > 0 } tokenName && configuration[tokenName] is { Length: > 0 } token)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        var name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        return new FetchedFile(name ?? Path.GetFileName(uri.AbsolutePath), response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream", buffer.ToArray());
    }

    // Header values can't hold line breaks, and a label value is plain text already (ModelSecurity.IsValidValue), so a comma
    // separated list is safe.
    private static void AddHeaders(HttpRequestMessage message, LabelValue label)
    {
        if (label.Level is { Length: > 0 } level)
        {
            message.Headers.TryAddWithoutValidation("X-Linkbase-Label-Level", level);
        }

        if (label.AnyOf.Count > 0)
        {
            message.Headers.TryAddWithoutValidation("X-Linkbase-Label-AnyOf", string.Join(",", label.AnyOf));
        }

        if (label.AllOf.Count > 0)
        {
            message.Headers.TryAddWithoutValidation("X-Linkbase-Label-AllOf", string.Join(",", label.AllOf));
        }
    }
}
