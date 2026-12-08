using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Linkbase.Tests;

// DropAppUser changes a database with data in it and makes graph_nodes again, which row security depends on.
[Trait("Category", "Database")]
public class DropAppUserMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Before = "CountChangesInChangeSet";

    [Fact]
    public async Task Keeps_the_records_and_leaves_graph_nodes_under_the_viewers_row_security()
    {
        var connectionString = await fixture.CreateEmptyDatabaseAsync() + ";Pooling=false";
        await using var db = new LinkbaseDbContext(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(Before);
        await RunAsync(connectionString, """
            INSERT INTO node_type (name, sort_order) VALUES ('Thing', 1);
            INSERT INTO node (id, user_id, type, key, name, props) VALUES ('thing:1', 1, 'Thing', '1', 'Kept', '{}');
            """);
        await RowSecurity.EnableAsync(db);

        await migrator.MigrateAsync();

        Assert.True(await ViewerViewAsync(db));
        Assert.Equal("Kept", (await db.GraphNodes.AsNoTracking().SingleAsync()).Name);
        // What model migrate does next, which grants the new view to the app's role.
        await RowSecurity.UpgradeAsync(db);
        Assert.True(await db.Database.SqlQueryRaw<bool>("SELECT has_table_privilege('linkbase_app', 'graph_nodes', 'SELECT') AS \"Value\"").SingleAsync());

        await migrator.MigrateAsync(Before);

        Assert.True(await ViewerViewAsync(db));
        Assert.Equal(1L, await db.Database.SqlQueryRaw<long>("SELECT user_id AS \"Value\" FROM graph_nodes").SingleAsync());
    }

    private static Task<bool> ViewerViewAsync(LinkbaseDbContext db) =>
        db.Database.SqlQueryRaw<bool>(
            "SELECT coalesce('security_invoker=true' = ANY(reloptions), false) AS \"Value\" FROM pg_class WHERE oid = 'public.graph_nodes'::regclass")
            .SingleAsync();

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
