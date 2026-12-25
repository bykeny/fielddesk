using System.Text.Json.Nodes;
using FieldDesk.Api.Features.Evals;
using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;

namespace FieldDesk.Tests;

public class RetrievalEvalTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_output_has_one_entry_per_case_and_no_labelled_answers()
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        await using var db = PostgresFixture.CreateContext(database);
        var cases = await SeedData.ReadAsync<List<SeedCase>>(Path.Combine(AppContext.BaseDirectory, "cases.json"), Cancel);
        var eval = new RetrievalEval(
            db, new HybridSearch(db, new FakeEmbeddings()), new EmbeddingOptions("fake", FakeEmbeddings.Dimensions, "unused"));

        var json = RetrievalEval.ToJson(await eval.RunAsync(await LoadManualsAsync(), cases, Cancel));

        Assert.DoesNotContain("expected", json, StringComparison.OrdinalIgnoreCase);
        // Read by name, because the Python gate depends on exactly these names.
        var entries = JsonNode.Parse(json)!["cases"]!.AsArray();
        Assert.Equal(cases.Select(c => c.Id), entries.Select(e => (string)e!["id"]!));
        foreach (var (seedCase, entry) in cases.Zip(entries))
        {
            var returned = entry!["retrieval"]!["returned"]!.AsArray();
            Assert.Equal(seedCase.Input.DeviceSerial is null ? 0 : 5, returned.Count);
        }
    }

    [Theory]
    [InlineData("fake", "\n\n## New section\n\nText")]
    [InlineData("other-model", "")]
    public async Task An_outdated_database_fails_instead_of_giving_a_wrong_score(string model, string addedText)
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        await using var db = PostgresFixture.CreateContext(database);
        var manuals = (await LoadManualsAsync()).Select(m => m with { Text = m.Text + addedText }).ToList();
        var eval = new RetrievalEval(
            db, new HybridSearch(db, new FakeEmbeddings()),
            new EmbeddingOptions(model, FakeEmbeddings.Dimensions, "unused"));

        var exception = await Assert.ThrowsAsync<SeedException>(() => eval.RunAsync(manuals, [], Cancel));

        Assert.Contains("Run \"seed\" first", exception.Message);
    }

    private static Task<List<LoadedManual>> LoadManualsAsync() =>
        ManualLibrary.LoadAsync(Path.Combine(AppContext.BaseDirectory, "manuals", "manuals.json"), Cancel);
}
