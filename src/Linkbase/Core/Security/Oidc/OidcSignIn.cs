using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Linkbase.Core.Security.Oidc;

// Sign-in through an OpenID Connect provider (Security:Identity = "oidc"): Entra ID, Okta, Keycloak, Auth0, Google Workspace, or
// anything else that publishes /.well-known/openid-configuration. The deployment gives an authority and a client id (AuthSettings);
// the rest is here. The user is sent to the provider, comes back with a code (with PKCE), and holds a cookie. What they may see
// comes from the claims in that sign-in and each model's `claims` grant sources, exactly as for any other principal.
public static class OidcSignIn
{
    public const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string Scheme = OpenIdConnectDefaults.AuthenticationScheme;

    // When the sign-in ends, as unix seconds. The cookie's own expiry guards the next request; this lets a circuit that is already
    // open notice (SessionAuthenticationStateProvider).
    public const string SessionEnd = "linkbase_session_end";

    public static void Add(IServiceCollection services, IConfiguration configuration)
    {
        var settings = AuthSettings.Oidc(configuration);

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieScheme;
            options.DefaultChallengeScheme = Scheme;
        })
        .AddCookie(CookieScheme, options =>
        {
            options.Cookie.Name = "linkbase-session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.LoginPath = "/signin";
            // A fixed length, not a sliding one, so a person removed at the provider loses access within SessionMinutes.
            options.ExpireTimeSpan = TimeSpan.FromMinutes(settings.SessionMinutes);
            options.SlidingExpiration = false;
            options.Events.OnSigningIn = context =>
            {
                var time = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
                var end = time.GetUtcNow().AddMinutes(settings.SessionMinutes).ToUnixTimeSeconds();
                (context.Principal?.Identity as ClaimsIdentity)?.AddClaim(new Claim(SessionEnd, end.ToString(System.Globalization.CultureInfo.InvariantCulture)));

                // Keep only the ID token, which sign-out needs to tell the provider who is leaving. The others only make the cookie bigger.
                var tokens = context.Properties.GetTokens().Where(t => t.Name == "id_token").ToList();
                context.Properties.StoreTokens(tokens);
                return Task.CompletedTask;
            };
        })
        .AddOpenIdConnect(Scheme, options =>
        {
            options.SignInScheme = CookieScheme;
            options.Authority = settings.Authority;
            options.ClientId = settings.ClientId;
            options.ClientSecret = settings.ClientSecret;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.UsePkce = true;
            options.SaveTokens = true;
            // Keep the provider's own claim names ("groups", "preferred_username") so a model file can name them as the provider does.
            options.MapInboundClaims = false;
            options.GetClaimsFromUserInfoEndpoint = settings.UserInfo;
            options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
            options.Scope.Clear();
            foreach (var scope in new[] { "openid", "profile" }.Concat(settings.Scopes).Distinct(StringComparer.Ordinal))
            {
                options.Scope.Add(scope);
            }

            options.Events.OnTokenValidated = context =>
            {
                if (context.Principal?.Identity is ClaimsIdentity identity && Payload(context.SecurityToken) is { } payload)
                {
                    using (payload)
                    {
                        ClaimPaths.AddMissing(identity, ClaimPaths.Flatten(payload.RootElement, settings.ClaimPaths));
                    }
                }

                return Task.CompletedTask;
            };
            options.Events.OnUserInformationReceived = context =>
            {
                if (context.Principal?.Identity is ClaimsIdentity identity)
                {
                    ClaimPaths.AddMissing(identity, ClaimPaths.TopLevel(context.User.RootElement));
                    ClaimPaths.AddMissing(identity, ClaimPaths.Flatten(context.User.RootElement, settings.ClaimPaths));
                }

                return Task.CompletedTask;
            };
        });

        // Everything needs a signed-in person except what says otherwise (health probes, static files, the sign-in routes).
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        // A circuit outlives the request that opened it, so it is told when the sign-in has ended.
        services.AddScoped<AuthenticationStateProvider, SessionAuthenticationStateProvider>();
    }

    // The routes the sign-in uses. /signin is where the cookie scheme sends anyone not signed in, and it goes straight to the provider.
    public static void Map(WebApplication app)
    {
        app.MapGet("/signin", (string? returnUrl) =>
            Results.Challenge(new AuthenticationProperties { RedirectUri = LocalOrHome(returnUrl) }, [Scheme])).AllowAnonymous();

        // Ends this app's sign-in and, where the provider supports it, the provider's too, so "sign out" really signs out.
        app.MapGet("/signout", async (IOptionsMonitor<OpenIdConnectOptions> options, HttpContext context) =>
        {
            // Not every provider has an end-session endpoint, and asking the handler to use one that isn't there fails the request.
            var schemes = new List<string> { CookieScheme };
            try
            {
                var configuration = await options.Get(Scheme).ConfigurationManager!.GetConfigurationAsync(context.RequestAborted);
                if (!string.IsNullOrEmpty(configuration.EndSessionEndpoint))
                {
                    schemes.Add(Scheme);
                }
            }
            catch (InvalidOperationException)
            {
                // The provider can't be reached to ask. This app's own sign-in still ends.
            }

            return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, schemes);
        }).AllowAnonymous();
    }

    // Only an address on this site, so a crafted link can't send someone to another one after they sign in.
    public static string LocalOrHome(string? returnUrl) =>
        returnUrl is { Length: > 0 } && returnUrl[0] == '/' && (returnUrl.Length == 1 || (returnUrl[1] != '/' && returnUrl[1] != '\\')) ? returnUrl : "/";

    // The payload of a validated token, to read the claims the handler didn't copy. Null for a token that isn't a JWT.
    internal static JsonDocument? Payload(SecurityToken? token)
    {
        if (token is not JsonWebToken jwt)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(Base64UrlEncoder.Decode(jwt.EncodedPayload));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}

// Bearer tokens for /api from the identity provider, as well as API keys. A token shaped like an API key goes to that scheme and
// any other goes to the JWT one, so both can be used against the same address.
public static class JwtSignIn
{
    public static void Add(IServiceCollection services, IConfiguration configuration)
    {
        var settings = JwtSettings.From(configuration);
        var paths = AuthSettings.Paths(configuration);

        services.AddAuthentication()
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = settings.Authority;
                options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidAudience = settings.Audience,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (context.Principal?.Identity is ClaimsIdentity identity && OidcSignIn.Payload(context.SecurityToken) is { } payload)
                        {
                            using (payload)
                            {
                                ClaimPaths.AddMissing(identity, ClaimPaths.Flatten(payload.RootElement, paths));
                            }
                        }

                        return Task.CompletedTask;
                    },
                };
            })
            .AddPolicyScheme(JwtSettings.CombinedScheme, "API keys and bearer tokens", options =>
            {
                options.ForwardDefaultSelector = context =>
                    context.Request.Headers.Authorization.ToString().StartsWith("Bearer " + Api.ApiKeyToken.Prefix, StringComparison.OrdinalIgnoreCase)
                        ? Api.ApiSettings.KeyScheme
                        : JwtBearerDefaults.AuthenticationScheme;
            });
    }
}

// The same server authentication state, ended when the sign-in's own time is up. Without this a circuit opened an hour before a
// sign-in expired would go on acting as that person until the tab was closed.
public sealed class SessionAuthenticationStateProvider(ILoggerFactory loggers, TimeProvider time) : RevalidatingServerAuthenticationStateProvider(loggers)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken) =>
        Task.FromResult(!Ended(authenticationState.User, time.GetUtcNow()));

    // True once the sign-in's own end has passed. A principal with no end (another scheme's) is left alone.
    public static bool Ended(ClaimsPrincipal user, DateTimeOffset now) =>
        long.TryParse(user.FindFirstValue(OidcSignIn.SessionEnd), System.Globalization.CultureInfo.InvariantCulture, out var end) && now.ToUnixTimeSeconds() >= end;
}
