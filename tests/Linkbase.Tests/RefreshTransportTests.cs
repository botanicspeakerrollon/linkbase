using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Linkbase.Core.Refresh;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// How a refresh source is called over HTTP (INT-7): where the key goes, what the call may not do, and how a source that
// misbehaves is reported. Nothing here opens a connection.
public sealed class RefreshTransportTests
{
    private const string Secret = "k3y";

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler, IHttpClientFactory
    {
        public List<(HttpMethod Method, Uri Url, HttpRequestHeaders Headers, string? Body)> Calls { get; } = [];
        public List<string> Clients { get; } = [];

        public HttpClient CreateClient(string name)
        {
            Clients.Add(name);
            return new HttpClient(this, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request.Method, request.RequestUri!, request.Headers, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }

    private static HttpResponseMessage Ok(string body = "{}") => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static (HttpTransport Transport, RefreshSource Source, Server Server) Arrange(
        Func<HttpRequestMessage, HttpResponseMessage>? respond = null, params (string Key, string? Value)[] settings)
    {
        var all = settings.ToDictionary(s => "Refresh:Sources:apm:" + s.Key, s => s.Value);
        all.TryAdd("Refresh:Sources:apm:BaseUrl", "https://apm.test");
        all["Keys:apm"] = Secret;
        var sources = new RefreshSources(new ConfigurationBuilder().AddInMemoryCollection(all).Build());
        var server = new Server(respond ?? (_ => Ok()));
        return (new HttpTransport(server, sources), sources.Find("apm")!, server);
    }

    private static Task<TransportResponse> SendAsync(
        (HttpTransport Transport, RefreshSource Source, Server Server) world, string path = "/v1/a", string method = "GET", string? body = null,
        IReadOnlyDictionary<string, string>? headers = null) =>
        world.Transport.SendAsync(world.Source, method, path, body, headers, CancellationToken.None);

    [Theory]
    [InlineData("//evil.test/x")]
    [InlineData("v1/a")]
    [InlineData("https://evil.test/x")]
    public async Task A_path_that_would_leave_the_sources_host_is_never_sent(string path)
    {
        var world = Arrange(settings: [("Auth:Scheme", "bearer"), ("Auth:Secret", "Keys:apm")]);

        var answer = await SendAsync(world, path);

        Assert.Equal(0, answer.Status);
        Assert.Contains("leave the source's host", answer.Error);
        Assert.Empty(world.Server.Calls);
    }

    [Fact]
    public async Task A_source_with_no_usable_address_is_never_sent()
    {
        var world = Arrange(settings: [("BaseUrl", "nonsense")]);

        var answer = await SendAsync(world);

        Assert.Contains("no usable BaseUrl", answer.Error);
        Assert.Empty(world.Server.Calls);
    }

    [Fact]
    public async Task A_post_carries_its_body_and_a_plain_get_carries_no_credentials()
    {
        var world = Arrange(_ => Ok("""{"status":"up"}"""));

        var answer = await SendAsync(world, "/v1/ask", "POST", """{"id":"s1"}""");

        Assert.Equal((200, """{"status":"up"}""", "https://apm.test/v1/ask"), (answer.Status, answer.Body, answer.Url));
        var call = Assert.Single(world.Server.Calls);
        Assert.Equal((HttpMethod.Post, """{"id":"s1"}"""), (call.Method, call.Body));
        Assert.Null(call.Headers.Authorization);
        Assert.Equal(HttpTransport.ClientName, Assert.Single(world.Server.Clients));
    }

    [Fact]
    public async Task A_source_that_may_be_on_a_private_network_uses_the_other_client()
    {
        var world = Arrange(settings: [("AllowInsecure", "true")]);

        await SendAsync(world);

        Assert.Equal(HttpTransport.InsecureClientName, Assert.Single(world.Server.Clients));
    }

    [Fact]
    public async Task A_key_goes_where_its_scheme_says()
    {
        var header = Arrange(settings: [("Auth:Scheme", "header"), ("Auth:Name", "X-Key"), ("Auth:Secret", "Keys:apm")]);
        await SendAsync(header);
        Assert.Equal(Secret, Assert.Single(header.Server.Calls[0].Headers.GetValues("X-Key")));

        var bearer = Arrange(settings: [("Auth:Scheme", "Bearer"), ("Auth:Secret", "Keys:apm")]);
        await SendAsync(bearer);
        Assert.Equal($"Bearer {Secret}", bearer.Server.Calls[0].Headers.Authorization!.ToString());

        var basic = Arrange(settings: [("Auth:Scheme", "basic"), ("Auth:Secret", "Keys:apm")]);
        await SendAsync(basic);
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret))}", basic.Server.Calls[0].Headers.Authorization!.ToString());
    }

    // The address that is logged and kept with a record's value must never hold the key.
    [Fact]
    public async Task A_key_in_the_query_is_sent_but_never_reported()
    {
        var world = Arrange(settings: [("Auth:Scheme", "query"), ("Auth:Name", "key"), ("Auth:Secret", "Keys:apm")]);

        var answer = await SendAsync(world, "/v1/a?x=1");

        Assert.Equal($"?x=1&key={Secret}", world.Server.Calls[0].Url.Query);
        Assert.Equal("https://apm.test/v1/a", answer.Url);
    }

    [Fact]
    public async Task A_kinds_own_headers_replace_the_configured_authorization()
    {
        var world = Arrange(settings: [("Auth:Scheme", "bearer"), ("Auth:Secret", "Keys:apm")]);

        await SendAsync(world, headers: new Dictionary<string, string> { ["Authorization"] = "Token abc", ["X-Trace"] = "1" });

        var sent = world.Server.Calls[0].Headers;
        Assert.Equal("Token abc", sent.Authorization!.ToString());
        Assert.Equal("1", Assert.Single(sent.GetValues("X-Trace")));
    }

    [Fact]
    public async Task How_long_to_wait_is_read_as_a_delay_or_a_date()
    {
        var delay = await SendAsync(Arrange(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("slow down") };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return response;
        }));
        Assert.Equal((429, TimeSpan.FromSeconds(30)), (delay.Status, delay.RetryAfter!.Value));

        var date = await SendAsync(Arrange(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("later") };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(10));
            return response;
        }));
        Assert.InRange(date.RetryAfter!.Value, TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(11));
    }

    // Over the limit whether the length is announced or only found by reading.
    private sealed class Unannounced(int bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(new byte[bytes]).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_answer_over_the_limit_is_dropped(bool announced)
    {
        var bytes = HttpTransport.MaxBytes + 1;
        var world = Arrange(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = announced ? new ByteArrayContent(new byte[bytes]) : new Unannounced(bytes) });

        var answer = await SendAsync(world);

        Assert.Null(answer.Body);
        Assert.Contains("over 1 MB", answer.Error);
    }

    [Fact]
    public async Task A_source_that_cant_be_reached_or_never_answers_is_reported_not_thrown()
    {
        var refused = await SendAsync(Arrange(_ => throw new HttpRequestException("refused")));
        Assert.Equal(0, refused.Status);
        Assert.Contains("couldn't connect", refused.Error);

        var slow = await SendAsync(Arrange(_ => throw new TaskCanceledException()));
        Assert.Contains("no answer within", slow.Error);
    }

    [Fact]
    public async Task The_handler_that_checks_addresses_never_follows_redirects_and_refuses_a_private_host()
    {
        using var open = HttpTransport.Handler(allowPrivate: true);
        Assert.False(open.AllowAutoRedirect);
        Assert.Null(open.ConnectCallback);

        using var guarded = new HttpClient(HttpTransport.Handler(allowPrivate: false));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => guarded.GetAsync(new Uri("http://localhost:9/")));
        Assert.Contains("private network", ex.ToString());
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task<(ReplayTransport Transport, RefreshSource Source, Clock Clock, string File)> ReplayAsync(string script)
    {
        var file = Path.Combine(Path.GetTempPath(), $"replay-{Guid.NewGuid():N}.csv");
        await System.IO.File.WriteAllTextAsync(file, script);
        var sources = new RefreshSources(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Refresh:Sources:apm:Mode"] = "replay",
            ["Refresh:Sources:apm:Replay:File"] = file,
        }).Build());
        var clock = new Clock(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        return (new ReplayTransport(clock, f => f), sources.Find("apm")!, clock, file);
    }

    [Fact]
    public async Task A_replay_reads_quoted_fields_and_starts_again_after_its_last_row()
    {
        var replay = await ReplayAsync("at_seconds,path,body\r\n0,/a,\"{\"\"v\"\":1,\r\n\"\"w\"\":2}\"\r\n\r\n20,/a,second\r\n5,/b,only");
        try
        {
            async Task<(int, string?)> AtAsync(int seconds, string path)
            {
                replay.Clock.Now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
                var answer = await replay.Transport.SendAsync(replay.Source, "GET", path, null, null, CancellationToken.None);
                return (answer.Status, answer.Body);
            }

            Assert.Equal((200, "{\"v\":1,\r\n\"w\":2}"), await AtAsync(0, "/a"));
            Assert.Equal((200, "second"), await AtAsync(25, "/a"));
            Assert.Equal(404, (await AtAsync(0, "/b")).Item1);
            // The script lasts ten seconds past its last row, then begins again.
            Assert.Equal((200, "{\"v\":1,\r\n\"w\":2}"), await AtAsync(31, "/a"));
        }
        finally
        {
            System.IO.File.Delete(replay.File);
        }
    }

    [Theory]
    [InlineData("at_seconds,path,body\nsoon,/a,x\n")]
    [InlineData("at_seconds,path,body\n-1,/a,x\n")]
    [InlineData("at_seconds,path,body\n1,/a\n")]
    [InlineData("")]
    public async Task A_replay_file_with_a_bad_line_is_reported(string script)
    {
        var replay = await ReplayAsync(script);
        try
        {
            var answer = await replay.Transport.SendAsync(replay.Source, "GET", "/a", null, null, CancellationToken.None);

            Assert.Equal(0, answer.Status);
            Assert.Contains("can't be read", answer.Error);
        }
        finally
        {
            System.IO.File.Delete(replay.File);
        }
    }
}
