using System.Net;
using System.Text;
using Linkbase.Core.Extraction;

namespace Linkbase.Tests;

// What the page fetcher accepts and what it turns away, beyond the failures in PageTextFetcherFailureTests. Nothing here leaves
// the machine: the site is stubbed, and the one real connection attempt is to a name that resolves to this machine.
public sealed class PageTextFetcherTests
{
    private sealed class Site(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request;
            return Task.FromResult(respond());
        }
    }

    // A body whose length isn't announced, so the limit has to be found by reading.
    private sealed class Unannounced(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static string Article(string sentence) =>
        "<html><head><title>A made-up crag</title></head><body><article><h1>A made-up crag</h1>"
        + string.Concat(Enumerable.Repeat($"<p>{sentence} The rock here is sound and the routes are well spaced across the face, so queues are rare.</p>", 8))
        + "</article></body></html>";

    private static HttpResponseMessage Page(byte[] bytes, string? contentType = "text/html")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        if (contentType is not null)
        {
            response.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        return response;
    }

    private static Task<PageText> FetchAsync(Func<HttpResponseMessage> respond, string url = "https://example.com/crag") =>
        new PageTextFetcher(new HttpClient(new Site(respond))).FetchAsync(url, CancellationToken.None);

    [Fact]
    public async Task A_readable_page_gives_its_title_and_text_and_the_site_is_told_who_is_asking()
    {
        var site = new Site(() => Page(Encoding.UTF8.GetBytes(Article("Gritstone slabs."))));

        var page = await new PageTextFetcher(new HttpClient(site)).FetchAsync("  https://example.com/crag  ", CancellationToken.None);

        Assert.Equal("A made-up crag", page.Title);
        Assert.Contains("Gritstone slabs.", page.Text);
        Assert.Equal(PageTextFetcher.UserAgent, site.Asked!.Headers.GetValues("User-Agent").Aggregate((a, b) => $"{a} {b}"));
    }

    [Theory]
    [InlineData("text/html; charset=iso-8859-1", "iso-8859-1")]
    [InlineData("text/html; charset=\"utf-8\"", "utf-8")]
    [InlineData("text/html; charset=not-a-charset", "utf-8")]
    [InlineData(null, "utf-8")]
    public async Task The_text_is_read_in_the_pages_own_encoding_or_utf8(string? contentType, string written)
    {
        var page = await FetchAsync(() => Page(Encoding.GetEncoding(written).GetBytes(Article("Crème brûlée corner.")), contentType));

        Assert.Contains("Crème brûlée corner.", page.Text);
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("ftp://example.com/file")]
    [InlineData("/relative/path")]
    [InlineData("file:///etc/passwd")]
    public async Task Only_a_full_web_address_is_fetched(string url)
    {
        var ex = await Assert.ThrowsAsync<PageFetchFailedException>(() => FetchAsync(() => throw new InvalidOperationException("Nothing should be sent."), url));

        Assert.Contains("http://", ex.Message);
    }

    [Fact]
    public async Task A_refusal_from_the_site_is_passed_on_with_the_advice_to_paste()
    {
        var ex = await Assert.ThrowsAsync<PageFetchFailedException>(() => FetchAsync(() => new HttpResponseMessage(HttpStatusCode.Forbidden)));

        Assert.Contains("403", ex.Message);
        Assert.Contains("paste", ex.Message);
    }

    [Fact]
    public async Task Something_that_isnt_a_web_page_is_turned_away()
    {
        var ex = await Assert.ThrowsAsync<PageFetchFailedException>(() => FetchAsync(() => Page("%PDF"u8.ToArray(), "application/pdf")));

        Assert.Contains("application/pdf", ex.Message);
    }

    [Fact]
    public async Task A_page_over_the_limit_is_stopped_even_when_no_length_is_announced()
    {
        var ex = await Assert.ThrowsAsync<PageFetchFailedException>(() => FetchAsync(() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new Unannounced(new byte[(5 * 1024 * 1024) + 1]) }));

        Assert.Contains("too large", ex.Message);
    }

    // The check on the address text can't see what a name resolves to, so the connection itself checks again.
    [Fact]
    public async Task The_connection_refuses_a_name_that_resolves_to_this_machine()
    {
        using var client = new HttpClient(new SocketsHttpHandler { ConnectCallback = PublicAddress.ConnectAsync });

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("http://localhost:9/")));

        Assert.Contains("private network", ex.ToString());
    }
}
