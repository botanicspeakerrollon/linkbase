using Linkbase.Core.Security.Oidc;
using Linkbase.Data;

namespace Linkbase.Core.Security;

// Who is an administrator, decided by a claim of the sign-in rather than by a list kept here:
//
//   Auth:Admin:Claim    the claim to look at, such as groups, roles or realm_access.roles (see Auth:ClaimPaths)
//   Auth:Admin:Values   the values that make someone an administrator
//
// An administrator may do what Duties lists, and nothing else depends on it. It says what someone may do, never what they may
// see: that comes only from the labels and their grants.
//
// With no Auth:Admin:Claim set (or a blank one) everyone who can use the app is an administrator, which is how it has always
// behaved, so a deployment that doesn't sign anyone in, or signs in example users like the demo, is unchanged. With one set, a
// user holding none of the values is not, a claim with no values makes nobody one, and a user nobody knows never is. This is
// checked where the work is done (labelling, importing, changing or making a model, refreshing) and not only in the menus.
public sealed class AdminAccess(IConfiguration configuration, ICurrentUserAccessor user)
{
    public const string RefusedMessage = "Only an administrator can do that. Who is one is set by Auth:Admin in this deployment's settings.";

    // What only an administrator may do, as the pages say it. Keep it in step with SEC-15 in docs/requirements.md.
    public const string Duties = "label records, import, change the model, make a new model and use the Refresh page";

    public bool Restricted => IsRestricted(configuration);

    private static bool IsRestricted(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Auth:Admin:Claim"]);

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
        if (!IsRestricted(configuration))
        {
            return true;
        }

        if (user.Id is null)
        {
            return false;
        }

        var claim = configuration["Auth:Admin:Claim"]!.Trim();
        var values = AuthSettings.ListOf(configuration, "Auth:Admin:Values");
        return user.Claims.Any(c => c.Key == claim && values.Contains(c.Value, StringComparer.Ordinal));
    }
}
