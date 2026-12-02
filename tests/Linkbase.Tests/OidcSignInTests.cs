using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Linkbase.Core;
using Linkbase.Data;

namespace Linkbase.Tests;

// The whole sign-in against a real OpenID Connect provider: Dex, started in a container, with its mock connector that signs in
// as a fixed person without asking. The app is started the way a deployment starts it, with only a URL and a client id.
[Trait("Category", "Database")]
[Trait("Category", "Provider")]
public sealed class OidcSignInTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private IContainer? _dex;
    private string _issuer = "";
    private string _appUrl = "";

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async Task InitializeAsync()
    {
        var port = FreePort();
        var appPort = FreePort();
        while (appPort == port)
        {
            appPort = FreePort();
        }

        _appUrl = $"http://127.0.0.1:{appPort}";
        _issuer = $"http://127.0.0.1:{port}/dex";
        var config = $$"""
            issuer: {{_issuer}}
            storage:
              type: memory
            web:
              http: 0.0.0.0:5556
            oauth2:
              skipApprovalScreen: true
            enablePasswordDB: false
            connectors:
              - type: mockCallback
                id: mock
                name: Example
            staticClients:
              - id: linkbase
                name: Linkbase
                public: true
                redirectURIs:
                  - {{_appUrl}}/signin-oidc
            """;
        _dex = new ContainerBuilder("ghcr.io/dexidp/dex:v2.41.1")
            .WithPortBinding(port, 5556)
            .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes(config), "/etc/dex/config.yaml")
            .WithCommand("dex", "serve", "/etc/dex/config.yaml")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(5556).ForPath("/dex/.well-known/openid-configuration")))
            .Build();
        await _dex.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_dex is not null)
        {
            await _dex.DisposeAsync();
        }
    }

    // The consultancy model (copied beside its CSV files for the load), with Practice taken from the "groups" claim through a map instead of from the model file's users.
    private async Task<string> StartAppAsync(params string[] more)
    {
        var store = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        var text = File.ReadAllText(RepoPaths.Resolve("models/consultancy/model.json")).Replace(
            """"anyOf": { "name": "Practice", "values": [ "Design", "Engineering", "Delivery" ] },"""",
            """"anyOf": { "name": "Practice", "values": [ "Design", "Engineering", "Delivery" ], "source": { "type": "claims", "claim": "groups", "map": { "authors": "Design", "other": "Delivery" } } },"""");
        var path = Path.Combine(RepoPaths.Resolve("models/consultancy"), $"oidc-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, text);
        try
        {
            await TestModels.LoadAsync(store, path, TextWriter.Null);
        }
        finally
        {
            File.Delete(path);
        }

        var connection = store.ConnectionString;
        return await RunningApp.StartAsync(
            connection,
            [
            $"--urls={_appUrl}",
            "--Security:Identity=oidc",
            $"--Auth:Oidc:Authority={_issuer}",
            "--Auth:Oidc:ClientId=linkbase",
            "--Auth:Oidc:RequireHttpsMetadata=false",
            "--Auth:Oidc:Scopes=groups",
            $"--ConnectionStrings:Consultancy={connection}",
            $"--ConnectionStrings:SwissRail={connection}",
            $"--ConnectionStrings:ClimbingDemo={connection}",
            $"--ConnectionStrings:LinkbaseCode={connection}",
            $"--ConnectionStrings:ArchiMate={connection}",
            .. more,
            ]);
    }

    // A browser, near enough: follows redirects and keeps cookies by name. The sign-in's own cookies are marked Secure, which a browser
    // accepts from 127.0.0.1 over http but HttpClient's CookieContainer does not, so the cookies are kept here.
    private sealed class Browser : IDisposable
    {
        private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        private readonly Dictionary<string, string> _cookies = [];

        public List<Uri> Seen { get; } = [];

        public async Task<(HttpResponseMessage Response, string Body)> GetAsync(string url)
        {
            var uri = new Uri(url);
            for (var hop = 0; hop < 25; hop++)
            {
                Seen.Add(uri);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (_cookies.Count > 0)
                {
                    request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
                }

                var response = await _http.SendAsync(request);
                if (response.Headers.TryGetValues("Set-Cookie", out var set))
                {
                    foreach (var line in set)
                    {
                        var pair = line.Split(';')[0];
                        var eq = pair.IndexOf('=');
                        var name = pair[..eq];
                        var value = pair[(eq + 1)..];
                        if (value.Length == 0 || line.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                        {
                            _cookies.Remove(name);
                        }
                        else
                        {
                            _cookies[name] = value;
                        }
                    }
                }

                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
                {
                    uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
                    continue;
                }

                return (response, await response.Content.ReadAsStringAsync());
            }

            throw new InvalidOperationException("Too many redirects.");
        }

        public void Dispose() => _http.Dispose();
    }

    [Fact]
    public async Task Signing_in_through_the_provider_shows_its_claims_and_what_the_model_makes_of_them()
    {
        var app = await StartAppAsync();
        using var browser = new Browser();

        // Nobody is signed in, so the page sends the browser to the provider, which sends it back signed in.
        var (page, html) = await browser.GetAsync($"{app}/account");

        Assert.True(page.StatusCode == HttpStatusCode.OK, $"{browser.Seen[^1]} {html}");
        Assert.Contains(browser.Seen, u => u.AbsolutePath.StartsWith("/dex/", StringComparison.Ordinal));
        Assert.StartsWith(app, browser.Seen[^1].ToString(), StringComparison.Ordinal);
        Assert.Contains("authors", html);
        Assert.Contains("Design", html);
        Assert.DoesNotContain("Not signed in", html);
    }

    [Fact]
    public async Task Signing_out_ends_the_session_so_the_next_request_goes_to_the_provider_again()
    {
        var app = await StartAppAsync();
        using var browser = new Browser();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"{app}/account")).Response.StatusCode);

        // Signed in, a second visit stays on the app.
        browser.Seen.Clear();
        await browser.GetAsync($"{app}/account");
        Assert.DoesNotContain(browser.Seen, u => u.AbsolutePath.StartsWith("/dex/", StringComparison.Ordinal));

        // Signing out sends the browser home, which now needs a sign-in, so it goes to the provider again (its mock connector signs in
        // without asking, so it comes back). This provider has no end-session endpoint, which must not make signing out fail.
        browser.Seen.Clear();
        var (response, _) = await browser.GetAsync($"{app}/signout");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(browser.Seen, u => u.AbsolutePath.StartsWith("/dex/", StringComparison.Ordinal));
    }
}
