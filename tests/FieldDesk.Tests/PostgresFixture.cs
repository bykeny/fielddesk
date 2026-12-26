using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;
using FieldDesk.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace FieldDesk.Tests;

/// <summary>One PostgreSQL container for the whole test run. Each caller gets its own empty database.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>Names a new database that does not exist yet. Migrating creates it.</summary>
    public string NewDatabase() => new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
    {
        Database = $"test_{Guid.NewGuid():N}",
        // Every database has its own pool. Without this, idle connections add up to the limit of the server.
        ConnectionIdleLifetime = 1,
        ConnectionPruningInterval = 1
    }.ConnectionString;

    public static FieldDeskDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<FieldDeskDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseVector())
            .Options);

    /// <summary>Seeds with a new context each time, like a new run of the command.</summary>
    public static async Task SeedAsync(
        string connectionString, string? casesPath = null, ILogger<DatabaseSeeder>? logger = null,
        string? manualsPath = null, IEmbeddingGenerator<string, Embedding<float>>? generator = null,
        bool resetDevices = false)
    {
        await using var db = CreateContext(connectionString);
        var seeder = new DatabaseSeeder(
            db, generator ?? new FakeEmbeddings(), new EmbeddingOptions("fake", FakeEmbeddings.Dimensions, "unused"),
            logger ?? NullLogger<DatabaseSeeder>.Instance);
        await seeder.SeedAsync(
            Path.Combine(AppContext.BaseDirectory, "devices.json"),
            casesPath ?? Path.Combine(AppContext.BaseDirectory, "cases.json"),
            manualsPath ?? Path.Combine(AppContext.BaseDirectory, "manuals", "manuals.json"),
            resetDevices,
            TestContext.Current.CancellationToken);
    }
}
