using System.Net;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Tests;

public class ServiceEndpointTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_returns_200_when_the_database_is_reachable()
    {
        var database = postgres.NewDatabase();
        await using var db = PostgresFixture.CreateContext(database);
        await db.Database.MigrateAsync(Cancel);

        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync("/health", database));
    }

    [Fact]
    public async Task Health_returns_503_when_the_database_is_not_reachable() =>
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            await GetStatusAsync("/health", "Host=127.0.0.1;Port=1;Database=none;Username=none"));

    [Theory]
    [InlineData("Development", HttpStatusCode.OK)]
    [InlineData("Production", HttpStatusCode.NotFound)]
    public async Task OpenApi_is_only_available_in_development(string environment, HttpStatusCode expected) =>
        Assert.Equal(expected, await GetStatusAsync("/openapi/v1.json", postgres.NewDatabase(), environment));

    private static async Task<HttpStatusCode> GetStatusAsync(
        string url, string database, string environment = "Development")
    {
        await using var api = new ApiFactory(database, environment);
        using var client = api.CreateClient();
        using var response = await client.GetAsync(url, Cancel);
        return response.StatusCode;
    }
}
