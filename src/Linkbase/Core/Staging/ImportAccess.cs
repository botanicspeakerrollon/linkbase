using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Staging;

// An import holds what was in someone's file (rows, names, notes), which has no labels of its own and so no row policy. With
// row security on, only the person who brought it in may read it or act on it. Being an administrator says what a person may
// do, not what they may see, so it makes no difference here.
internal static class ImportAccess
{
    public static async Task<IQueryable<ImportBatch>> ReadableAsync(LinkbaseDbContext db, ICurrentUserAccessor? users, CancellationToken cancellationToken)
    {
        var batches = db.ImportBatches.AsNoTracking();
        if (!await RowSecurity.IsEnabledAsync(db, cancellationToken))
        {
            return batches;
        }

        var user = await users.IdAsync(cancellationToken);
        return batches.Where(b => b.CreatedBy == user);
    }
}
