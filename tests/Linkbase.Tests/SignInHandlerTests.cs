using System.Security.Claims;
using System.Text.Json;
using Linkbase.Core.Security.Oidc;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Linkbase.Tests;

// What the sign-in handlers do with a sign-in once the provider has answered (SEC-2). The whole round trip with a real provider
// is in OidcSignInTests; these run the app's own steps without one.
public sealed class SignInHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ServiceProvider Build(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Auth:Oidc:Authority"] = "https://login.example.test/realm/",
            ["Auth:Oidc:ClientId"] = "linkbase",
            ["Auth:Jwt:Audience"] = "linkbase-api",
            ["Auth:ClaimPaths"] = "realm_access.roles",
        };
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(new Clock());
        OidcSignIn.Add(services, configuration);
        JwtSignIn.Add(services, configuration);
        return services.BuildServiceProvider();
    }

    private static T Options<T>(IServiceProvider services, string scheme)
        where T : class => services.GetRequiredService<IOptionsMonitor<T>>().Get(scheme);

    private static ClaimsPrincipal Someone() => new(new ClaimsIdentity([new Claim("sub", "sam")], "test"));

    // An unsigned token is enough: by the time these handlers run, the signature has been checked.
    private static JsonWebToken Token(string payload) => new(
        $"{Base64UrlEncoder.Encode("""{"alg":"none"}""")}.{Base64UrlEncoder.Encode(payload)}.");

    private const string Roles = """{"sub":"sam","realm_access":{"roles":["authors","editors"]}}""";

    private static IEnumerable<string> RolesOf(ClaimsPrincipal user) => user.FindAll("realm_access.roles").Select(c => c.Value);

    [Fact]
    public void The_provider_is_used_with_a_code_and_pkce_and_asks_for_the_extra_scopes_once()
    {
        using var services = Build(("Auth:Oidc:Scopes", "groups,profile"), ("Auth:Oidc:SessionMinutes", "30"));

        var oidc = Options<OpenIdConnectOptions>(services, OidcSignIn.Scheme);
        var cookie = Options<CookieAuthenticationOptions>(services, OidcSignIn.CookieScheme);

        Assert.Equal("https://login.example.test/realm", oidc.Authority);
        Assert.True(oidc.UsePkce);
        Assert.Equal("code", oidc.ResponseType);
        Assert.False(oidc.MapInboundClaims);
        Assert.Equal(["openid", "profile", "groups"], oidc.Scope);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.False(cookie.SlidingExpiration);
        Assert.Equal(TimeSpan.FromMinutes(30), cookie.ExpireTimeSpan);
        Assert.Equal("/signin", cookie.LoginPath);
    }

    [Fact]
    public async Task Signing_in_records_when_it_ends_and_keeps_only_the_id_token()
    {
        using var services = Build(("Auth:Oidc:SessionMinutes", "30"));
        var cookie = Options<CookieAuthenticationOptions>(services, OidcSignIn.CookieScheme);
        var properties = new AuthenticationProperties();
        properties.StoreTokens([new AuthenticationToken { Name = "id_token", Value = "id" }, new AuthenticationToken { Name = "access_token", Value = "access" }]);
        var user = Someone();
        var context = new CookieSigningInContext(
            new DefaultHttpContext { RequestServices = services },
            new AuthenticationScheme(OidcSignIn.CookieScheme, null, typeof(CookieAuthenticationHandler)),
            cookie, user, properties, new CookieOptions());

        await cookie.Events.SigningIn(context);

        Assert.Equal(Now.AddMinutes(30).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), user.FindFirstValue(OidcSignIn.SessionEnd));
        Assert.Equal("id", Assert.Single(properties.GetTokens()).Value);
        Assert.False(SessionAuthenticationStateProvider.Ended(user, Now.AddMinutes(29)));
        Assert.True(SessionAuthenticationStateProvider.Ended(user, Now.AddMinutes(30)));
    }

    [Fact]
    public async Task Claims_nested_in_the_token_or_the_user_info_are_copied_without_repeats()
    {
        using var services = Build();
        var oidc = Options<OpenIdConnectOptions>(services, OidcSignIn.Scheme);
        var scheme = new AuthenticationScheme(OidcSignIn.Scheme, null, typeof(OpenIdConnectHandler));
        var http = new DefaultHttpContext { RequestServices = services };
        var user = Someone();

        await oidc.Events.TokenValidated(new Microsoft.AspNetCore.Authentication.OpenIdConnect.TokenValidatedContext(http, scheme, oidc, user, new AuthenticationProperties())
        {
            SecurityToken = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(),
        });
        Assert.Empty(RolesOf(user));

        using var info = JsonDocument.Parse("""{"sub":"sam","email":"sam@example.test","realm_access":{"roles":["authors"]}}""");
        await oidc.Events.UserInformationReceived(new UserInformationReceivedContext(http, scheme, oidc, user, new AuthenticationProperties()) { User = info });
        await oidc.Events.UserInformationReceived(new UserInformationReceivedContext(http, scheme, oidc, user, new AuthenticationProperties()) { User = info });

        Assert.Equal(["authors"], RolesOf(user));
        Assert.Equal("sam@example.test", Assert.Single(user.FindAll("email")).Value);
        Assert.Single(user.FindAll("sub"));
    }

    [Fact]
    public async Task A_bearer_token_gives_the_same_nested_claims()
    {
        using var services = Build();
        var jwt = Options<JwtBearerOptions>(services, JwtBearerDefaults.AuthenticationScheme);
        var context = new Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext(
            new DefaultHttpContext { RequestServices = services },
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)), jwt)
        {
            Principal = Someone(),
            SecurityToken = Token(Roles),
        };

        await jwt.Events.TokenValidated(context);

        Assert.Equal(["authors", "editors"], RolesOf(context.Principal));
        Assert.Equal("linkbase-api", jwt.TokenValidationParameters.ValidAudience);
        Assert.True(jwt.TokenValidationParameters.ValidateIssuer);
        Assert.True(jwt.TokenValidationParameters.ValidateAudience);
        Assert.True(jwt.TokenValidationParameters.ValidateLifetime);
    }

    [Theory]
    [InlineData("Bearer lb_abc123", Linkbase.Core.Api.ApiSettings.KeyScheme)]
    [InlineData("Bearer eyJhbGciOi.payload.signature", JwtBearerDefaults.AuthenticationScheme)]
    [InlineData("", JwtBearerDefaults.AuthenticationScheme)]
    public void The_api_sends_each_token_to_the_scheme_that_can_read_it(string authorization, string scheme)
    {
        using var services = Build();
        var policy = Options<PolicySchemeOptions>(services, JwtSettings.CombinedScheme);
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = authorization.Replace("lb_", Linkbase.Core.Api.ApiKeyToken.Prefix, StringComparison.Ordinal);

        Assert.Equal(scheme, policy.ForwardDefaultSelector!(http));
    }
}
