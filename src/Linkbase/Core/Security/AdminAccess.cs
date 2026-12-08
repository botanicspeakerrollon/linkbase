using Linkbase.Core.Security.Oidc;
using Linkbase.Data;

namespace Linkbase.Core.Security;

// Who may change labels, bring data in and use the Refresh page, decided by a claim of the sign-in rather than by a list kept here:
//
//   Auth:Admin:Claim    the claim to look at, such as groups, roles or realm_access.roles (see Auth:ClaimPaths)
//   Auth:Admin:Values   the values that make someone an administrator
//
// With no Auth:Admin:Claim set everyone who can use the app is an administrator, which is how it has always behaved, so a
// deployment that doesn't sign anyone in (or doesn't care) is unchanged. With one set, a user holding none of the values is not,
// and a user nobody knows never is. This is checked where the work is done (labelling, importing) and not only in the menus.
public sealed class AdminAccess(IConfiguration configuration, ICurrentUserAccessor user)
{
    public const string RefusedMessage = "Only an administrator can do that. Who is one is set by Auth:Admin in this deployment's settings.";

    public bool Restricted => configuration["Auth:Admin:Claim"] is { Length: > 0 };

    public async ValueTask<bool> IsAdminAsync(CancellationToken cancellationToken = default) =>
        !Restricted || Holds(await user.GetAsync(cancellationToken), configuration);

    // Throws the message the pages show when the user may not.
    public async ValueTask RequireAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsAdminAsync(cancellationToken))
        {
            throw new LinkbaseValidationException(RefusedMessage);
        }
    }

    public static bool Holds(CurrentUser user, IConfiguration configuration)
    {
        var claim = configuration["Auth:Admin:Claim"];
        if (string.IsNullOrEmpty(claim))
        {
            return true;
        }

        if (user.Id is null)
        {
            return false;
        }

        var values = AuthSettings.ListOf(configuration, "Auth:Admin:Values");
        return user.Claims.Any(c => c.Key == claim && values.Contains(c.Value, StringComparer.Ordinal));
    }
}
