using System.Security.Claims;
using System.Text.Json;
using Linkbase.Core;
using Linkbase.Core.Api;
using Linkbase.Core.Security;
using Linkbase.Core.Security.Oidc;
using Linkbase.Data;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// The parts of sign-in that need no identity provider: reading a deployment's settings, finding claims in a token's JSON, who is
// an administrator, and when a sign-in has ended. The provider itself is covered by OidcSignInTests.
public sealed class OidcSettingsTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, v.Value))).Build();

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void A_flat_groups_array_becomes_one_claim_per_value()
    {
        var claims = ClaimPaths.Flatten(Json("""{"groups":["staff","finance"]}"""), ["groups"]);

        Assert.Equal(["staff", "finance"], claims.Select(c => c.Value));
        Assert.All(claims, c => Assert.Equal("groups", c.Type));
    }

    [Fact]
    public void A_nested_path_is_found_and_named_by_the_path()
    {
        var claims = ClaimPaths.Flatten(Json("""{"realm_access":{"roles":["admin","user"]}}"""), ["realm_access.roles"]);

        Assert.Equal(["admin", "user"], claims.Select(c => c.Value));
        Assert.All(claims, c => Assert.Equal("realm_access.roles", c.Type));
    }

    [Fact]
    public void A_claim_named_by_a_url_is_found_before_its_dots_are_split()
    {
        var claims = ClaimPaths.Flatten(Json("""{"https://example.com/roles":["editor"]}"""), ["https://example.com/roles"]);

        Assert.Equal("editor", Assert.Single(claims).Value);
    }

    [Fact]
    public void A_path_that_is_not_there_gives_nothing_and_does_not_throw()
    {
        Assert.Empty(ClaimPaths.Flatten(Json("""{"a":1}"""), ["b.c", "a.b", ""]));
        Assert.Empty(ClaimPaths.Flatten(Json("[1]"), ["a"]));
    }

    [Fact]
    public void Numbers_and_booleans_are_claims_and_objects_are_not()
    {
        var claims = ClaimPaths.Flatten(Json("""{"level":3,"on":true,"obj":{"x":1}}"""), ["level", "on", "obj"]);

        Assert.Equal(["3", "true"], claims.Select(c => c.Value));
    }

    [Fact]
    public void Adding_claims_does_not_repeat_one_the_identity_already_has()
    {
        var identity = new ClaimsIdentity([new Claim("groups", "staff")]);

        ClaimPaths.AddMissing(identity, [new Claim("groups", "staff"), new Claim("groups", "finance")]);

        Assert.Equal(["staff", "finance"], identity.FindAll("groups").Select(c => c.Value));
    }

    [Fact]
    public void Oidc_settings_need_an_authority_and_a_client()
    {
        Assert.Throws<InvalidOperationException>(() => AuthSettings.Oidc(Config()));
        Assert.Throws<InvalidOperationException>(() => AuthSettings.Oidc(Config(("Auth:Oidc:Authority", "https://idp.example/realms/a"))));
        Assert.Throws<InvalidOperationException>(() => AuthSettings.Oidc(Config(("Auth:Oidc:Authority", "not a url"), ("Auth:Oidc:ClientId", "x"))));
        Assert.Throws<InvalidOperationException>(() => AuthSettings.Oidc(Config(("Auth:Oidc:Authority", "ftp://idp.example"), ("Auth:Oidc:ClientId", "x"))));
        Assert.Throws<InvalidOperationException>(() =>
            AuthSettings.Oidc(Config(("Auth:Oidc:Authority", "https://idp.example"), ("Auth:Oidc:ClientId", "x"), ("Auth:Oidc:SessionMinutes", "0"))));
    }

    [Fact]
    public void Oidc_settings_have_safe_defaults_and_read_lists_as_arrays_or_commas()
    {
        var settings = AuthSettings.Oidc(Config(
            ("Auth:Oidc:Authority", "https://idp.example/realms/a/"), ("Auth:Oidc:ClientId", "linkbase"),
            ("Auth:Oidc:Scopes", "groups, roles"), ("Auth:ClaimPaths:0", "realm_access.roles")));

        Assert.Equal("https://idp.example/realms/a", settings.Authority);
        Assert.Null(settings.ClientSecret);
        Assert.True(settings.RequireHttpsMetadata);
        Assert.False(settings.UserInfo);
        Assert.Equal(AuthSettings.DefaultSessionMinutes, settings.SessionMinutes);
        Assert.Equal(["groups", "roles"], settings.Scopes);
        Assert.Equal(["realm_access.roles"], settings.ClaimPaths);
    }

    [Fact]
    public void Bearer_tokens_for_the_api_are_off_until_an_audience_is_named()
    {
        Assert.False(JwtSettings.Enabled(Config(("Auth:Oidc:Authority", "https://idp.example"))));
        Assert.True(JwtSettings.Enabled(Config(("Auth:Jwt:Audience", "linkbase"))));
        Assert.Throws<InvalidOperationException>(() => JwtSettings.From(Config(("Auth:Jwt:Audience", "linkbase"))));

        var settings = JwtSettings.From(Config(("Auth:Jwt:Audience", "linkbase"), ("Auth:Oidc:Authority", "https://idp.example/")));
        Assert.Equal("https://idp.example", settings.Authority);
        Assert.Equal("linkbase", settings.Audience);
    }

    [Fact]
    public void The_api_scheme_is_keys_alone_until_bearer_tokens_are_on_and_an_explicit_scheme_wins()
    {
        Assert.Equal(ApiSettings.KeyScheme, ApiSettings.Scheme(Config()));
        Assert.Equal(JwtSettings.CombinedScheme, ApiSettings.Scheme(Config(("Auth:Jwt:Audience", "linkbase"))));
        Assert.Equal("Mine", ApiSettings.Scheme(Config(("Auth:Jwt:Audience", "linkbase"), ("Api:Scheme", "Mine"))));
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/explore?x=1", "/explore?x=1")]
    [InlineData("/", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("evil", "/")]
    public void Only_an_address_on_this_site_is_gone_back_to_after_signing_in(string? returnUrl, string expected) =>
        Assert.Equal(expected, OidcSignIn.LocalOrHome(returnUrl));

    [Fact]
    public void A_sign_in_ends_at_its_end_time_and_one_without_an_end_is_left_alone()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        ClaimsPrincipal Principal(long? end) => new(new ClaimsIdentity(end is null ? [] : [new Claim(OidcSignIn.SessionEnd, end.Value.ToString())], "test"));

        Assert.False(SessionAuthenticationStateProvider.Ended(Principal(now.ToUnixTimeSeconds() + 1), now));
        Assert.True(SessionAuthenticationStateProvider.Ended(Principal(now.ToUnixTimeSeconds()), now));
        Assert.True(SessionAuthenticationStateProvider.Ended(Principal(now.ToUnixTimeSeconds() - 60), now));
        Assert.False(SessionAuthenticationStateProvider.Ended(Principal(null), now));
    }

    private static CurrentUser User(string? id, params (string Type, string Value)[] claims) =>
        new(id, claims.Select(c => KeyValuePair.Create(c.Type, c.Value)).ToList());

    [Fact]
    public void With_no_admin_claim_set_everyone_is_an_administrator()
    {
        Assert.True(AdminAccess.Holds(User("ann"), Config()));
        Assert.True(AdminAccess.Holds(CurrentUser.Anonymous, Config()));
    }

    [Fact]
    public void The_shipped_demo_settings_name_no_administrators_so_every_demo_user_is_one()
    {
        var demo = new ConfigurationBuilder()
            .AddJsonFile(RepoPaths.Resolve("src/Linkbase/appsettings.json"))
            .AddJsonFile(RepoPaths.Resolve("src/Linkbase/appsettings.Demo.json"))
            .Build();

        Assert.True(AdminAccess.Holds(User("ann"), demo));
    }

    [Fact]
    public void With_an_admin_claim_set_only_those_holding_one_of_its_values_are()
    {
        var config = Config(("Auth:Admin:Claim", "groups"), ("Auth:Admin:Values", "linkbase-admins, owners"));

        Assert.True(AdminAccess.Holds(User("ann", ("groups", "owners")), config));
        Assert.False(AdminAccess.Holds(User("bob", ("groups", "staff")), config));
        Assert.False(AdminAccess.Holds(User("cat", ("roles", "owners")), config));
        Assert.False(AdminAccess.Holds(User("dan"), config));
        Assert.False(AdminAccess.Holds(CurrentUser.Anonymous, config));
    }

    [Fact]
    public void A_claim_with_no_values_named_makes_nobody_an_administrator()
    {
        Assert.False(AdminAccess.Holds(User("ann", ("groups", "owners")), Config(("Auth:Admin:Claim", "groups"))));
    }

    [Fact]
    public async Task Requiring_an_administrator_refuses_with_the_message_the_pages_show()
    {
        var config = Config(("Auth:Admin:Claim", "groups"), ("Auth:Admin:Values", "owners"));

        await new AdminAccess(config, new FixedUser(User("ann", ("groups", "owners")))).RequireAsync();

        var refused = await Assert.ThrowsAsync<LinkbaseValidationException>(async () =>
            await new AdminAccess(config, new FixedUser(User("bob", ("groups", "staff")))).RequireAsync());
        Assert.Equal(AdminAccess.RefusedMessage, refused.Message);
    }

    private sealed class FixedUser(CurrentUser user) : ICurrentUserAccessor
    {
        public ValueTask<CurrentUser> GetAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(user);
    }
}
