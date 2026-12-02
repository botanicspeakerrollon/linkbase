using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Linkbase.Core.Security;

// What one part of one model comes to for the signed-in user, and why. Claim names and values are shown as the sign-in sent them,
// because "my group isn't in the map" is the usual reason a person sees less than expected.
public sealed record PartAccess(string Key, string Name, string Source, string? Claim, IReadOnlyList<string> ClaimValues,
    IReadOnlyList<string> Ignored, IReadOnlyList<string> Held, string Note);

public sealed record ModelAccess(string Key, string Name, bool UsesSecurity, bool RowSecurity, string? Problem, IReadOnlyList<PartAccess> Parts);

public sealed record AccountView(string? UserId, IReadOnlyList<KeyValuePair<string, string>> Claims, bool AdminRestricted, bool IsAdmin,
    IReadOnlyList<ModelAccess> Models);

// The "what did my identity provider send me" page's reading. For each model it resolves the user as the model's own grant sources
// would, so what is shown is what the database is told, not a guess at it.
public sealed class AccountInspector(ModelCatalog catalog, ViewerDirectories directories, ICurrentUserAccessor accessor, AdminAccess admin)
{
    public async Task<AccountView> InspectAsync(CancellationToken cancellationToken = default)
    {
        var user = await accessor.GetAsync(cancellationToken);
        var models = new List<ModelAccess>();
        foreach (var model in catalog.Models)
        {
            models.Add(await ModelAsync(model, user, cancellationToken));
        }

        return new AccountView(user.Id, user.Claims.OrderBy(c => c.Key, StringComparer.Ordinal).ThenBy(c => c.Value, StringComparer.Ordinal).ToList(),
            admin.Restricted, await admin.IsAdminAsync(cancellationToken), models);
    }

    private async Task<ModelAccess> ModelAsync(ModelInfo model, CurrentUser user, CancellationToken cancellationToken)
    {
        ModelSecurity? security;
        try
        {
            // Read directly: the model's settings are not row-secured, and this must not depend on the user a circuit stands for.
            await using var db = new LinkbaseDbContext(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(catalog.ConnectionString(model)).Options);
            security = LabelCodec.FromJson(await db.ModelSettings.AsNoTracking().Select(s => s.Security).SingleOrDefaultAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            return new ModelAccess(model.Key, model.Name, false, model.RowSecurity, "This model's database couldn't be read.", []);
        }

        if (security is not { Enabled: true })
        {
            return new ModelAccess(model.Key, model.Name, false, model.RowSecurity, null, []);
        }

        var viewer = await directories.For(security).ResolveAsync(user, cancellationToken);
        var parts = new List<PartAccess>();
        foreach (var (key, part) in security.Parts)
        {
            var held = key switch
            {
                ModelSecurity.LevelKey => viewer.Level >= 0 && part.Values is { } values && viewer.Level < values.Count ? [values[viewer.Level]] : (IReadOnlyList<string>)[],
                ModelSecurity.AnyOfKey => viewer.AnyOf.Order(StringComparer.Ordinal).ToList(),
                _ => viewer.AllOf.Order(StringComparer.Ordinal).ToList(),
            };
            parts.Add(Describe(key, part, user, held));
        }

        return new ModelAccess(model.Key, model.Name, true, model.RowSecurity, null, parts);
    }

    private static PartAccess Describe(string key, SecurityPart part, CurrentUser user, IReadOnlyList<string> held)
    {
        var source = part.Source ?? new GrantSource();
        switch (source.Type)
        {
            case GrantSourceType.Claims:
                var present = user.Claims.Where(c => c.Key == source.Claim).Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList();
                var ignored = source.Map is null ? [] : present.Where(v => !source.Map.ContainsKey(v)).ToList();
                var note = present.Count == 0
                    ? $"The sign-in has no claim called '{source.Claim}'. Check the scope the provider needs, and Auth:ClaimPaths for a nested claim."
                    : held.Count == 0 && source.Map is not null
                        ? "None of this claim's values are in the model's map, so nothing is granted."
                        : held.Count == 0 ? "The claim is there but holds nothing this part accepts." : "";
                return new PartAccess(key, part.Name, "claims", source.Claim, present, ignored, held, note);
            case GrantSourceType.Api:
                return new PartAccess(key, part.Name, "api", null, [], [], held, "Asked of the directory the model names, by user id.");
            case GrantSourceType.Custom:
                return new PartAccess(key, part.Name, $"custom ({source.Provider})", null, [], [], held, "Asked of a provider this deployment registered.");
            default:
                return new PartAccess(key, part.Name, "model file", null, [], [], held,
                    user.Id is null ? "Nobody is signed in." : held.Count == 0 ? $"'{user.Id}' isn't in the model file's users table for this part." : "");
        }
    }
}
