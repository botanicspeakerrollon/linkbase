namespace Linkbase.Core.Security.Oidc;

// The sign-in settings a deployment gives, and nothing else: which identity provider, who this app is to it, and how long a
// sign-in lasts. Everything else (which claim holds which grant) is in each model's security section. See docs/operations.md.
//
//   Security:Identity = oidc
//   Auth:Oidc:Authority      https://login.example.com/realms/acme   (the issuer; its /.well-known/openid-configuration is read)
//   Auth:Oidc:ClientId       linkbase
//   Auth:Oidc:ClientSecret   a secret; omit for a public client, which uses PKCE alone
//   Auth:Oidc:Scopes         extra scopes besides openid and profile, such as groups
//   Auth:Oidc:UserInfo       true to also read claims from the UserInfo endpoint
//   Auth:Oidc:SessionMinutes how long a sign-in lasts (default 480); the app doesn't extend it
//   Auth:ClaimPaths          dotted paths into the token to copy to claims, such as realm_access.roles
//   Auth:Jwt:Audience        turns on bearer tokens for /api; Auth:Jwt:Authority defaults to the Oidc one
//   Auth:Admin:Claim/Values  who the administrators are, by claim (see AdminAccess); unset means everyone who can sign in
public sealed record AuthSettings(
    string Authority,
    string ClientId,
    string? ClientSecret,
    IReadOnlyList<string> Scopes,
    bool UserInfo,
    bool RequireHttpsMetadata,
    int SessionMinutes,
    IReadOnlyList<string> ClaimPaths)
{
    public const int DefaultSessionMinutes = 480;

    // The settings for browser sign-in. Throws when something needed is missing, so a deployment that asked for sign-in never
    // starts open to everyone.
    public static AuthSettings Oidc(IConfiguration configuration)
    {
        var section = configuration.GetSection("Auth:Oidc");
        var authority = section["Authority"];
        var clientId = section["ClientId"];
        if (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException("Security:Identity is 'oidc', so Auth:Oidc:Authority and Auth:Oidc:ClientId must be set.");
        }

        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException($"Auth:Oidc:Authority '{authority}' isn't an http or https address.");
        }

        var minutes = section.GetValue("SessionMinutes", DefaultSessionMinutes);
        if (minutes < 1)
        {
            throw new InvalidOperationException("Auth:Oidc:SessionMinutes must be at least 1.");
        }

        return new AuthSettings(authority.TrimEnd('/'), clientId, section["ClientSecret"] is { Length: > 0 } secret ? secret : null,
            List(section.GetSection("Scopes")), section.GetValue("UserInfo", false), section.GetValue("RequireHttpsMetadata", true), minutes,
            List(configuration.GetSection("Auth:ClaimPaths")));
    }

    public static IReadOnlyList<string> Paths(IConfiguration configuration) => List(configuration.GetSection("Auth:ClaimPaths"));

    // A list given as an array, or as one comma-separated string, which is all an environment variable can hold.
    private static List<string> List(IConfigurationSection section)
    {
        var items = section.GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        if (items.Count == 0 && section.Value is { Length: > 0 } single)
        {
            items = single.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        return items;
    }

    public static List<string> ListOf(IConfiguration configuration, string key) => List(configuration.GetSection(key));
}

// Bearer tokens for /api from the same identity provider. Off unless Auth:Jwt:Audience is set, because a token must be checked
// against who it was issued for; accepting any token the provider signed would let a token made for another app in.
public sealed record JwtSettings(string Authority, string Audience, bool RequireHttpsMetadata)
{
    public const string CombinedScheme = "LinkbaseApi";

    public static bool Enabled(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Auth:Jwt:Audience"]);

    public static JwtSettings From(IConfiguration configuration)
    {
        var authority = configuration["Auth:Jwt:Authority"] is { Length: > 0 } own ? own : configuration["Auth:Oidc:Authority"];
        if (string.IsNullOrWhiteSpace(authority))
        {
            throw new InvalidOperationException("Auth:Jwt:Audience is set, so Auth:Jwt:Authority (or Auth:Oidc:Authority) must be too.");
        }

        return new JwtSettings(authority.TrimEnd('/'), configuration["Auth:Jwt:Audience"]!,
            configuration.GetValue("Auth:Jwt:RequireHttpsMetadata", configuration.GetValue("Auth:Oidc:RequireHttpsMetadata", true)));
    }
}
