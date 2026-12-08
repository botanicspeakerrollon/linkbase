using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Linkbase.Tests;

// `model migrate` sends each hand-written statement by itself, so one that doesn't end in a semicolon still works there. The
// script `dotnet ef migrations script` writes runs it into the next statement and fails (docs/migrations.md).
[Trait("Category", "Database")]
public sealed class MigrationScriptTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData(MigrationsSqlGenerationOptions.Default)]
    [InlineData(MigrationsSqlGenerationOptions.Idempotent)]
    public async Task The_generated_script_builds_a_database(MigrationsSqlGenerationOptions options)
    {
        var connectionString = await fixture.CreateEmptyDatabaseAsync();
        await using var db = new LinkbaseDbContext(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
        var script = db.GetService<IMigrator>().GenerateScript(options: options);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(script, connection);
        await command.ExecuteNonQueryAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
