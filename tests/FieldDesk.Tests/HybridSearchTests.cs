using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Knowledge;
using Microsoft.EntityFrameworkCore;
using Pgvector;

namespace FieldDesk.Tests;

public sealed class HybridSearchTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string SimKey = "trackpro-x2/manual#e-204-sim-not-detected";
    private const string SleepKey = "trackpro-x2/manual#sleep-mode";

    // Every query points at "Sleep mode", so the vectors alone would always put that section first.
    private static readonly FakeEmbeddings Embeddings = new(text =>
        text.StartsWith("task: ", StringComparison.Ordinal) || text.StartsWith("title: Sleep mode ", StringComparison.Ordinal)
            ? FakeEmbeddings.Axis(0)
            : null);

    private readonly string _database = postgres.NewDatabase();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await PostgresFixture.SeedAsync(_database, generator: Embeddings);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("e204")]
    [InlineData("E-204")]
    public async Task An_error_code_puts_its_section_first(string query)
    {
        var results = await SearchAsync(query);

        Assert.Equal(SimKey, results[0].SourceKey);
        Assert.True(results[0].ExactMatch);
        Assert.Equal("E-204: SIM not detected", results[0].Heading);
        Assert.Contains("nano-SIM", results[0].Content);
        Assert.All(results.Skip(1), r => Assert.False(r.ExactMatch));
    }

    [Fact]
    public async Task Only_sections_of_the_requested_model_are_returned()
    {
        int otherModelId;
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            var model = new DeviceModel { Code = "Other-1", Name = "Other" };
            db.ManualChunks.Add(new ManualChunk
            {
                Manual = new Manual
                {
                    DeviceModel = model, Title = "Other", SourcePath = "other.md", ContentHash = "x"
                },
                DeviceModel = model,
                Ordinal = 1,
                SourceKey = "other-1/manual#e-204-door-open",
                Heading = "E-204: Door open",
                Content = "Close the door.",
                ErrorCodes = ["E-204"],
                Embedding = new Vector(FakeEmbeddings.Axis(0))
            });
            await db.SaveChangesAsync(Cancel);
            otherModelId = model.Id;
        }

        var ours = await SearchAsync("E-204");
        var other = await SearchAsync("E-204", otherModelId);

        Assert.Equal(5, ours.Count);
        Assert.All(ours, r => Assert.StartsWith("trackpro-x2/", r.SourceKey));
        Assert.Equal("other-1/manual#e-204-door-open", Assert.Single(other).SourceKey);
    }

    [Theory]
    [InlineData("zzzz qqqq")]
    [InlineData("the and is it")]
    public async Task A_query_without_matching_words_still_returns_vector_results(string query)
    {
        var results = await SearchAsync(query);

        Assert.Equal(5, results.Count);
        Assert.Equal(SleepKey, results[0].SourceKey);
        Assert.Equal(0, results[0].Distance, precision: 5);
        Assert.All(results, r => Assert.False(r.ExactMatch));
    }

    [Fact]
    public async Task The_sql_is_the_same_as_in_the_docs()
    {
        var expected = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "hybrid-search.sql"), Cancel);
        var actual = Enumerable.Range(0, 4).Aggregate(HybridSearch.Sql, (sql, i) => sql.Replace($"{{{i}}}", $"${i + 1}"));

        Assert.Equal(expected.ReplaceLineEndings("\n").Trim(), actual.ReplaceLineEndings("\n"));
    }

    private async Task<List<SearchResult>> SearchAsync(string query, int? deviceModelId = null)
    {
        await using var db = PostgresFixture.CreateContext(_database);
        deviceModelId ??= (await db.DeviceModels.SingleAsync(m => m.Code == "TrackPro-X2", Cancel)).Id;
        return await new HybridSearch(db, Embeddings).SearchAsync(query, deviceModelId.Value, Cancel);
    }
}
