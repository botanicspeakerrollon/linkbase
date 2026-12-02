using Linkbase.Core.Security;

// In the root namespace so every writer can use it without another using.
namespace Linkbase;

public static class CurrentUserExtensions
{
    // The id to record against a change as who made it: null when there is no accessor (a tool run outside the app) or nobody is identified.
    public static async ValueTask<string?> IdAsync(this ICurrentUserAccessor? users, CancellationToken cancellationToken = default) =>
        users is null ? null : (await users.GetAsync(cancellationToken)).Id;
}
