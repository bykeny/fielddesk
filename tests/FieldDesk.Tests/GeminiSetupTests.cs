using System.Net;
using FieldDesk.Api.Features;
using Google.GenAI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace FieldDesk.Tests;

public class GeminiSetupTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// A developer's key is in the user secrets, which CI does not have. An environment variable has a higher priority
    /// than user secrets, so this test finds the problem on every computer.
    /// </summary>
    [Fact]
    public async Task The_test_host_never_has_a_real_Gemini_client()
    {
        const string variable = "Gemini__ApiKey";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "not-a-real-key");
        try
        {
            await using var api = new ApiFactory(postgres.NewDatabase());

            Assert.Null(api.Services.GetService<IChatClient>()?.GetService<Client>());
            Assert.Null(api.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>()
                .GetService<Client>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Fact]
    public async Task Without_a_key_the_API_starts_and_the_other_endpoints_work()
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        await using var api = new ApiFactory(database);
        using var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/tickets", Cancel)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Without_a_key_there_is_no_client(string? key) => Assert.Null(GeminiClient.Create(key));

    [Theory]
    [InlineData(true)]
    [InlineData(true, "--urls", "http://127.0.0.1:8099")]
    [InlineData(false, "seed")]
    [InlineData(false, "eval", "--suite", "retrieval", "--out", "out/results.json")]
    [InlineData(false, "embeddings")]
    [InlineData(false, "eval")]
    [InlineData(true, "eval", "--suite", "smoke", "--out", "out/results.json")]
    public void Commands_stay_cache_only(bool allowed, params string[] args) =>
        Assert.Equal(allowed, GeminiClient.IsAllowedFor(args));
}
