using FieldDesk.Api.Data;
using FieldDesk.Tests;
using Microsoft.EntityFrameworkCore;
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

    /// <summary>Returns a context for a new database that does not exist yet. Migrating creates it.</summary>
    public FieldDeskDbContext CreateContextForNewDatabase()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = $"test_{Guid.NewGuid():N}"
        }.ConnectionString;

        return new FieldDeskDbContext(new DbContextOptionsBuilder<FieldDeskDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseVector())
            .Options);
    }
}
