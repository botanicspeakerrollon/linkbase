using System.Net;
using Linkbase.Core.Security;
using Linkbase.Core.Upload;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

public sealed class HttpFileDestinationTests
{
    private sealed class Capture(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }

    private static HttpFileDestination Make(Capture handler, Dictionary<string, string?> settings) =>
        new(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

    private static readonly UploadRequest Request = new("a.csv", "text/csv", "x,y\n"u8.ToArray(), "default", "ava",
        new LabelValue("internal", ["Design"], ["Harbourline"]), new AttachedRecord("client:c2", "Client", "Greenleaf"));

    [Fact]
    public async Task The_file_label_and_record_are_posted_with_the_label_in_headers_and_the_token_by_name()
    {
        var handler = new Capture();
        var result = await Make(handler, new() { ["Upload:Url"] = "https://files.example.org/in", ["Upload:TokenName"] = "Upload:Token", ["Upload:Token"] = "t0ken" })
            .SendAsync(Request, default);

        Assert.True(result.Succeeded);
        Assert.Equal("https://files.example.org/in", handler.Request!.RequestUri!.ToString());
        Assert.Equal("internal", handler.Request.Headers.GetValues("X-Linkbase-Label-Level").Single());
        Assert.Equal("Design", handler.Request.Headers.GetValues("X-Linkbase-Label-AnyOf").Single());
        Assert.Equal("Bearer t0ken", handler.Request.Headers.Authorization!.ToString());
        Assert.Contains("name=label", handler.Body, StringComparison.Ordinal);
        Assert.Contains("client:c2", handler.Body, StringComparison.Ordinal);
        Assert.Contains("a.csv", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Headers_can_be_turned_off_and_a_refusal_is_reported()
    {
        var handler = new Capture(HttpStatusCode.InternalServerError);
        var result = await Make(handler, new() { ["Upload:Url"] = "https://files.example.org/in", ["Upload:LabelHeaders"] = "false" }).SendAsync(Request, default);

        Assert.False(result.Succeeded);
        Assert.Contains("500", result.Detail, StringComparison.Ordinal);
        Assert.False(handler.Request!.Headers.Contains("X-Linkbase-Label-Level"));
        Assert.Null(handler.Request.Headers.Authorization);
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task The_answer_says_where_the_file_is_and_it_is_fetched_from_there_with_the_token()
    {
        var handler = new Answer(request => request.Method == HttpMethod.Post
            ? new HttpResponseMessage(HttpStatusCode.Created) { Headers = { Location = new Uri("/files/7", UriKind.Relative) } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("x,y\n"u8.ToArray()) });
        var settings = new Dictionary<string, string?> { ["Upload:Url"] = "https://files.example.org/in", ["Upload:TokenName"] = "Upload:Token", ["Upload:Token"] = "t0ken" };
        var destination = new HttpFileDestination(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

        var sent = await destination.SendAsync(Request, default);
        var file = await destination.FetchAsync(sent.Reference!, 1024, default);

        Assert.Equal("/files/7", sent.Reference);
        Assert.Equal("https://files.example.org/files/7", handler.Seen.Last().ToString());
        Assert.Equal("x,y\n", System.Text.Encoding.UTF8.GetString(file!.Content));
        Assert.Equal("7", file.FileName);
    }

    [Theory]
    [InlineData("https://elsewhere.example.net/files/7")]
    [InlineData("//elsewhere.example.net/files/7")]
    public async Task A_reference_to_another_server_is_never_fetched(string reference)
    {
        var handler = new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) });
        var destination = new HttpFileDestination(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Upload:Url"] = "https://files.example.org/in" }).Build());

        Assert.Null(await destination.FetchAsync(reference, 1024, default));
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_not_returned()
    {
        var handler = new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2048]) });
        var destination = new HttpFileDestination(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Upload:Url"] = "https://files.example.org/in" }).Build());

        Assert.Null(await destination.FetchAsync("/files/7", 1024, default));
    }

    [Fact]
    public async Task A_bad_address_is_refused_without_a_request()
    {
        var handler = new Capture();
        var result = await Make(handler, new() { ["Upload:Url"] = "ftp://files.example.org" }).SendAsync(Request, default);

        Assert.False(result.Succeeded);
        Assert.Null(handler.Request);
    }
}
