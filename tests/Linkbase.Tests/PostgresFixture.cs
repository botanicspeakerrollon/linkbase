using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Data;
using Linkbase.Domains.Climbing.Data;
using Linkbase.Core.Graph;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Linkbase.Tests;

// One database per test run, with the real migrations applied. Tests share it, so each one creates its own uniquely named
// rows rather than assuming an empty table.
//
// Every test class asks for a PostgresFixture, which is only a handle on the one server for the whole run (PostgresServer),
// so classes run in parallel instead of queueing behind a shared collection. The server is torn down when the process exits.
//
// Normally it's a Postgres container from Testcontainers. Where Docker isn't available, such as a CI runner without
// Docker-in-Docker, LINKBASE_TEST_CONNECTION names a Postgres server instead (a GitLab `services: postgres`, say), whose
// user can create databases. The run then creates its own databases there and drops them all at the end.
internal sealed class PostgresServer
{
    public const string ServerVariable = "LINKBASE_TEST_CONNECTION";

    private readonly string? _server = Environment.GetEnvironmentVariable(ServerVariable) is { Length: > 0 } server ? server : null;
    private readonly PostgreSqlContainer? _container;
    private readonly List<string> _created = [];
    private string _connectionString = "";

    public PostgresServer()
    {
        if (_server is null)
        {
            _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        }
    }

    public string ConnectionString => _connectionString;

    public LinkbaseDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(_connectionString).Options);

    public IDbContextFactory<LinkbaseDbContext> ContextFactory() => new TestContextFactory(this);

    private sealed class TestContextFactory(PostgresServer fixture) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() => fixture.CreateContext();
    }

    // Databases made for a test are copies of a template that was migrated once, because applying every migration took longer
    // than the test. A template can't be copied while anything is connected to it, so its connections aren't pooled.
    private readonly SemaphoreSlim _templateLock = new(1, 1);
    private readonly Dictionary<string, string> _templates = [];

    private async Task<string> TemplateAsync(string key, Func<string, Task> prepare)
    {
        await _templateLock.WaitAsync();
        try
        {
            if (!_templates.TryGetValue(key, out var name))
            {
                name = $"tmpl_{Guid.NewGuid():N}";
                await prepare(await CreateDatabaseAsync(name) + ";Pooling=false");
                _templates[key] = name;
            }

            return name;
        }
        finally
        {
            _templateLock.Release();
        }
    }

    private static async Task MigrateAsync(string connectionString)
    {
        await using var db = new LinkbaseDbContext(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
        await db.Database.MigrateAsync();
        await WithoutRequiredReasonsAsync(connectionString);
    }

    // The app asks for a reason with every change unless the model says otherwise, and most tests aren't about that. They get
    // a database where history is recorded but no reason is needed. HistoryTests turn it on.
    internal static async Task WithoutRequiredReasonsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO model_setting (id, record_history, require_reason) VALUES (1, true, false) ON CONFLICT (id) DO UPDATE SET require_reason = false", connection);
        await command.ExecuteNonQueryAsync();
    }

    // A separate, migrated database, with whatever the SQL puts in the generic store: a model the app has never heard of.
    // Nothing in it reaches the shared database that other tests use.
    public async Task<string> CreateModelDatabaseAsync(string insertRowsSql)
    {
        var template = await TemplateAsync("migrated", MigrateAsync);

        var connectionString = Pooled(await CreateDatabaseAsync($"model_{Guid.NewGuid():N}", template));

        // Straight to Npgsql, because EF would read the braces in the JSON as parameters.
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = insertRowsSql;
        await command.ExecuteNonQueryAsync();
        return connectionString;
    }

    // A migrated database with the climbing model file loaded and no records.
    public async Task<string> CreateClimbingDatabaseAsync()
    {
        var template = await TemplateAsync("climbing", async connectionString =>
        {
            await MigrateAsync(connectionString);
            await new ModelLoader(new ModelFactory(connectionString), Linkbase.Domains.RegisteredDomains.Registry).LoadAsync(RepoPaths.Resolve("models/climbing/model.json"), TextWriter.Null);
            await WithoutRequiredReasonsAsync(connectionString);
        });
        return Pooled(await CreateDatabaseAsync($"model_{Guid.NewGuid():N}", template));
    }

    // A database with no tables at all, as an app pointed at a new server would find.
    public async Task<string> CreateEmptyDatabaseAsync() => Pooled(await CreateDatabaseAsync($"empty_{Guid.NewGuid():N}"));

    // A test's own database keeps a small pool. Without one every operation opens a new connection, and on Windows the
    // thousands of closed sockets still waiting out their time make later tests fail at random. The fixture clears the pool
    // when it has finished with the database, and idle connections close themselves soon after in case a string derived
    // from this one made a pool of its own, because idle connections to hundreds of databases would use up the server's.
    private static string Pooled(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString)
    {
        MaxPoolSize = 10,
        ConnectionIdleLifetime = 2,
        ConnectionPruningInterval = 1,
    }.ConnectionString;

    public async Task StartAsync()
    {
        if (_container is not null)
        {
            await _container.StartAsync();
            // Through Docker Desktop on Windows a connection now and then stalls for 15 to 30 seconds before it goes through,
            // although Postgres itself is quick. The default 15 s gave up on those, so wait for them instead.
            _connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Timeout = 60, CommandTimeout = 60 }.ConnectionString;
        }
        else
        {
            _connectionString = await CreateDatabaseAsync($"linkbase_test_{Guid.NewGuid():N}");
        }

        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        await WithoutRequiredReasonsAsync(_connectionString);
    }

    public async Task StopAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        // Everything this run created, so a shared server is left as it was found.
        await using var connection = new NpgsqlConnection(_server);
        await connection.OpenAsync();
        foreach (var name in _created)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    // On the container, or on the given server, connecting through whichever database is already there.
    private async Task<string> CreateDatabaseAsync(string name, string? template = null)
    {
        var admin = _server ?? _connectionString;
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync();
            // The name is a generated GUID, and CREATE DATABASE can't take a parameter.
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}{(template is null ? "" : $" TEMPLATE {template}")}", connection);
            await create.ExecuteNonQueryAsync();
        }

        if (_container is null)
        {
            _created.Add(name);
        }

        return new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
    }
}

public sealed class PostgresFixture : IAsyncLifetime
{
    private static readonly Lazy<Task<PostgresServer>> Server = new(StartAsync);

    private PostgresServer _server = null!;

    private static async Task<PostgresServer> StartAsync()
    {
        var server = new PostgresServer();
        await server.StartAsync();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => server.StopAsync().GetAwaiter().GetResult();
        return server;
    }

    public async Task InitializeAsync() => _server = await Server.Value;

    // The last database this class asked for. The tests in a class run one at a time, so once another is asked for, or the
    // class ends, its test is over. Clearing a pool that is still in use only closes each connection as it is returned.
    private string? _database;

    public Task DisposeAsync()
    {
        ClearPools(Interlocked.Exchange(ref _database, null));
        return Task.CompletedTask;
    }

    private async Task<string> TrackAsync(Task<string> create)
    {
        var connectionString = await create;
        ClearPools(Interlocked.Exchange(ref _database, connectionString));
        return connectionString;
    }

    // Npgsql keeps a pool for each connection string, and the app's model catalog adds an option to the one it's given.
    private static void ClearPools(string? connectionString)
    {
        if (connectionString is null)
        {
            return;
        }

        var asTheAppOpensIt = new NpgsqlConnectionStringBuilder(connectionString) { Options = "-c jit=off" }.ConnectionString;
        foreach (var pool in new[] { connectionString, asTheAppOpensIt })
        {
            using var connection = new NpgsqlConnection(pool);
            NpgsqlConnection.ClearPool(connection);
        }
    }

    public string ConnectionString => _server.ConnectionString;

    public LinkbaseDbContext CreateContext() => _server.CreateContext();

    public IDbContextFactory<LinkbaseDbContext> ContextFactory() => _server.ContextFactory();

    public Task<string> CreateModelDatabaseAsync(string insertRowsSql) => TrackAsync(_server.CreateModelDatabaseAsync(insertRowsSql));

    public Task<string> CreateClimbingDatabaseAsync() => TrackAsync(_server.CreateClimbingDatabaseAsync());

    public Task<string> CreateEmptyDatabaseAsync() => TrackAsync(_server.CreateEmptyDatabaseAsync());
}
