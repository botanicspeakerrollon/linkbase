using Linkbase.Core;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Tests;

// Every table says how viewers are kept from what they may not see. A new table fails the first test until it is listed in
// RowSecurity.Tables, which is the moment to decide.
[Trait("Category", "Database")]
public sealed class RowSecurityTableTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> SecuredAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        await using var db = factory.CreateDbContext();
        await RowSecurity.EnableAsync(db);
        return factory;
    }

    private static Task<List<string>> NamesAsync(LinkbaseDbContext db, string sql) => db.Database.SqlQueryRaw<string>(sql).ToListAsync();

    private const string Relations =
        "select relname::text as \"Value\" from pg_class where relnamespace = 'public'::regnamespace and relkind in ('r', 'p', 'v', 'm')";

    [Fact]
    public async Task Every_table_and_view_is_listed()
    {
        await using var db = (await SecuredAsync()).CreateDbContext();

        var there = await NamesAsync(db, Relations);

        Assert.Equal(there.Order(StringComparer.Ordinal), RowSecurity.Tables.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_viewers_role_gets_what_the_list_says_and_each_policy_table_has_row_security()
    {
        await using var db = (await SecuredAsync()).CreateDbContext();

        var readable = await NamesAsync(db, Relations + " and has_table_privilege('linkbase_app', oid, 'select')");
        var changeable = await NamesAsync(db, Relations + " and has_table_privilege('linkbase_app', oid, 'update')");
        var secured = await NamesAsync(db, Relations + " and relrowsecurity");

        Assert.Equal(Listed(a => a != ViewerAccess.None), readable.Order(StringComparer.Ordinal));
        Assert.Equal(Listed(a => a is ViewerAccess.Policy or ViewerAccess.Definitions or ViewerAccess.FilteredInCode), changeable.Order(StringComparer.Ordinal));
        Assert.Equal(Listed(a => a == ViewerAccess.Policy).Where(t => !t.StartsWith("graph_", StringComparison.Ordinal)), secured.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_table_added_later_is_closed_and_upgrading_takes_back_what_was_given_before()
    {
        await using var db = (await SecuredAsync()).CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("create table later (id int); grant select on api_key to linkbase_app;");

        var before = await NamesAsync(db, Relations + " and has_table_privilege('linkbase_app', oid, 'select')");
        await RowSecurity.UpgradeAsync(db);
        var after = await NamesAsync(db, Relations + " and has_table_privilege('linkbase_app', oid, 'select')");

        Assert.DoesNotContain("later", before);
        Assert.Contains("api_key", before);
        Assert.DoesNotContain("api_key", after);
    }

    private static IEnumerable<string> Listed(Func<ViewerAccess, bool> which) =>
        RowSecurity.Tables.Where(t => which(t.Value)).Select(t => t.Key).Order(StringComparer.Ordinal);
}
