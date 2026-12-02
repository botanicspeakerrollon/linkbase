using System.Security.Claims;
using System.Text.Json;

namespace Linkbase.Core.Security.Oidc;

// Identity providers don't agree on where grants live in a token. Entra ID and Okta send a flat "groups" array, which a security
// part's `claims` source reads as it is. Keycloak nests roles under "realm_access.roles", and Auth0 uses a claim named by a URL.
// Naming such a path in Auth:ClaimPaths copies what it finds to a claim of that name, so a model file can say
// { "type": "claims", "claim": "realm_access.roles" } and nothing else has to know where the value was.
public static class ClaimPaths
{
    // The claims the paths find in a token's JSON, each named by its path. A path that isn't there gives nothing. A property whose
    // own name has dots in it ("https://example.com/roles") is found before the path is split.
    public static IReadOnlyList<Claim> Flatten(JsonElement root, IEnumerable<string> paths)
    {
        var claims = new List<Claim>();
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal))
        {
            if (Find(root, path) is { } found)
            {
                claims.AddRange(Values(found).Select(v => new Claim(path, v)));
            }
        }

        return claims;
    }

    // Every top-level string, number, boolean or array of them as claims, for a UserInfo response, whose values the handler
    // would otherwise drop unless a claim action named each one.
    public static IReadOnlyList<Claim> TopLevel(JsonElement root)
    {
        var claims = new List<Claim>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            return claims;
        }

        foreach (var property in root.EnumerateObject())
        {
            claims.AddRange(Values(property.Value).Select(v => new Claim(property.Name, v)));
        }

        return claims;
    }

    private static JsonElement? Find(JsonElement node, string path)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (node.TryGetProperty(path, out var whole))
        {
            return whole;
        }

        for (var dot = path.IndexOf('.', StringComparison.Ordinal); dot >= 0; dot = path.IndexOf('.', dot + 1))
        {
            if (node.TryGetProperty(path[..dot], out var child) && Find(child, path[(dot + 1)..]) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<string> Values(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is { Length: > 0 } text ? [text] : [],
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => [value.GetRawText()],
        JsonValueKind.Array => value.EnumerateArray().SelectMany(Values),
        _ => [],
    };

    // Adds the claims an identity doesn't already hold, so a value the handler already mapped isn't repeated.
    public static void AddMissing(ClaimsIdentity identity, IEnumerable<Claim> claims)
    {
        foreach (var claim in claims)
        {
            if (!identity.HasClaim(claim.Type, claim.Value))
            {
                identity.AddClaim(claim);
            }
        }
    }
}
