using System.Net;
using System.Text;
using Linkbase.Core.Llm;
using Linkbase.Core.Llm.Providers;
using Linkbase.Core.Upload;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// How the app copes with what an outside server answers: where an upload address says a file went, and what is said when a
// model server can't be used. Nothing here opens a connection.
public sealed class UploadAnswerAndModelServerTests
{
    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static HttpFileDestination Destination(Func<HttpResponseMessage> respond, params (string, string)[] settings) =>
        new(new HttpClient(new Answer(_ => respond())), Config([("Upload:Url", "https://files.example.test/in"), .. settings]));

    private static readonly UploadRequest Upload = new("a.bin", "not a type", [1, 2], "default", "a.person", null, new AttachedRecord("client:c1", "Client", "Made-up client"));

    [Theory]
    [InlineData("""{"url":"/files/9"}""", "/files/9")]
    [InlineData("""{"id":42}""", "42")]
    [InlineData("""{"url":true,"id":"7"}""", "7")]
    [InlineData("""{"url":""}""", null)]
    [InlineData("""{"other":1}""", null)]
    [InlineData("{ broken", null)]
    [InlineData("stored", null)]
    [InlineData("", null)]
    public async Task Where_the_file_went_is_read_from_the_answer_or_left_unknown(string body, string? reference)
    {
        var sent = await Destination(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }).SendAsync(Upload, default);

        Assert.True(sent.Succeeded);
        Assert.Equal(reference, sent.Reference);
    }

    [Fact]
    public void The_destination_is_named_as_the_deployment_says()
    {
        Assert.Equal("Upload address", Destination(() => new HttpResponseMessage()).Name);
        Assert.Equal("Archive", Destination(() => new HttpResponseMessage(), ("Upload:Name", "Archive")).Name);
        Assert.Equal("http", Destination(() => new HttpResponseMessage()).Id);
    }

    // The length isn't announced, so the limit has to be found while reading.
    private sealed class Unannounced(int bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(new byte[bytes]).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task A_fetched_file_keeps_its_name_and_is_refused_when_missing_or_too_big_however_it_arrives()
    {
        var named = Destination(() =>
        {
            var content = new ByteArrayContent([1]);
            content.Headers.TryAddWithoutValidation("Content-Disposition", "attachment; filename=\"report.csv\"");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        var fetched = await named.FetchAsync("/files/9", 10, default);
        Assert.Equal(("report.csv", "application/octet-stream"), (fetched!.FileName, fetched.ContentType));

        Assert.Null(await Destination(() => new HttpResponseMessage(HttpStatusCode.NotFound)).FetchAsync("/files/9", 10, default));
        Assert.Null(await Destination(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new Unannounced(11) }).FetchAsync("/files/9", 10, default));
    }

    private static Task<ToolCallResult> CallAsync(Func<HttpResponseMessage> respond, params (string, string)[] settings) =>
        new OpenAiToolClient(Config([("Llm:Model", "some-model"), .. settings]), new HttpClient(new Answer(_ => respond())))
            .CallToolAsync(new ToolCallRequest("system", "user", "record_data", "Records.", """{"type":"object"}""", 100), CancellationToken.None);

    private static async Task<string> RefusalAsync(Func<HttpResponseMessage> respond, params (string, string)[] settings) =>
        (await Assert.ThrowsAsync<LlmCallFailedException>(() => CallAsync(respond, settings))).Message;

    private static Func<HttpResponseMessage> Status(HttpStatusCode status, string body = "") =>
        () => new HttpResponseMessage(status) { Content = new StringContent(body) };

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected the API key")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate limiting")]
    [InlineData(HttpStatusCode.BadGateway, "had an error")]
    [InlineData(HttpStatusCode.BadRequest, "rejected the request")]
    public async Task A_refusal_from_the_model_server_says_what_to_check(HttpStatusCode status, string says) =>
        Assert.Contains(says, await RefusalAsync(Status(status)));

    [Fact]
    public async Task The_servers_own_message_is_passed_on_cut_short()
    {
        var long400 = await RefusalAsync(Status(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"" + new string('m', 400) + "\"}}"));

        Assert.Contains(new string('m', 300), long400);
        Assert.DoesNotContain(new string('m', 301), long400);
        Assert.Contains("rejected the request", await RefusalAsync(Status(HttpStatusCode.BadRequest, """{"error":{"message":5}}""")));
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_or_is_slow_or_misconfigured_is_said_plainly()
    {
        Assert.Contains("Couldn't reach the model server", await RefusalAsync(() => throw new HttpRequestException("refused")));
        Assert.Contains("took too long", await RefusalAsync(() => throw new TaskCanceledException()));
        Assert.Contains("isn't a web address", await RefusalAsync(Status(HttpStatusCode.OK), ("Llm:BaseUrl", "ftp://models.example.test")));
        var noModel = await Assert.ThrowsAsync<LlmCallFailedException>(() => new OpenAiToolClient(Config())
            .CallToolAsync(new ToolCallRequest("s", "u", "t", "d", "{}", 1), CancellationToken.None));
        Assert.Contains("Llm:Model isn't set", noModel.Message);
        Assert.Equal("openai", new OpenAiToolClient(Config()).Provider);
    }

    [Theory]
    [InlineData("content_filter", StopReasons.Refusal)]
    [InlineData("length", StopReasons.MaxTokens)]
    public void A_cut_off_or_filtered_answer_is_named_as_the_callers_expect(string reason, string expected) =>
        Assert.Equal(expected, OpenAiToolClient.ReadResult("{\"choices\":[{\"finish_reason\":\"" + reason + "\",\"message\":{}}]}").StopReason);
}
