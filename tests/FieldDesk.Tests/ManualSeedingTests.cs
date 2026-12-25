using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldDesk.Tests;

public sealed class ManualSeedingTests(PostgresFixture postgres) : IDisposable
{
    private readonly string _database = postgres.NewDatabase();
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task The_committed_cache_covers_every_chunk_and_eval_query()
    {
        // The real app settings and the real seed/embeddings.json.
        await using var api = new ApiFactory(_database);
        var cache = api.Services.GetRequiredService<EmbeddingCache>();
        var manuals = await ManualLibrary.LoadAsync(SeedCommand.GetPath(api.Services, "Seed:ManualsPath"), Cancel);
        var cases = await SeedData.ReadAsync<List<SeedCase>>(
            SeedCommand.GetPath(api.Services, "Seed:CasesPath"), Cancel);

        var texts = EmbeddingsCommand.GetTexts(manuals, cases);

        Assert.Equal(26, texts.Count);
        var missing = texts.Where(text => cache.Find(text) is null).Select(text => text.Split('\n')[0]).ToList();
        Assert.True(missing.Count == 0, $"Run the \"embeddings\" command. Missing: {string.Join(" / ", missing)}");
    }

    [Fact]
    public async Task Seeding_loads_the_manual_once()
    {
        await PostgresFixture.SeedAsync(_database);
        var first = await ReadChunksAsync();

        await PostgresFixture.SeedAsync(_database);

        Assert.Equal(16, first.Count);
        // The same IDs, so the second run did not replace the rows.
        Assert.Equal(first, await ReadChunksAsync());
        await using var db = PostgresFixture.CreateContext(_database);
        Assert.Equal("trackpro-x2-manual.md", (await db.Manuals.SingleAsync(Cancel)).SourcePath);
    }

    [Fact]
    public async Task A_changed_manual_replaces_its_chunks()
    {
        await PostgresFixture.SeedAsync(_database);
        var before = await ReadChunksAsync();
        var manifest = CopyManuals();
        await ReplaceInFileAsync("trackpro-x2-manual.md", "## Sleep mode", "## Deep sleep");

        await PostgresFixture.SeedAsync(_database, manualsPath: manifest);

        var after = await ReadChunksAsync();
        Assert.Equal(16, after.Count);
        Assert.Empty(before.Select(c => c.Id).Intersect(after.Select(c => c.Id)));
        Assert.Contains(after, c => c.SourceKey == "trackpro-x2/manual#deep-sleep");
        Assert.DoesNotContain(after, c => c.SourceKey == "trackpro-x2/manual#sleep-mode");
        await using var db = PostgresFixture.CreateContext(_database);
        Assert.Equal(1, await db.Manuals.CountAsync(Cancel));
    }

    [Fact]
    public async Task Changing_only_the_slug_replaces_the_chunks_and_their_source_keys()
    {
        await PostgresFixture.SeedAsync(_database);
        var before = await ReadChunksAsync();
        var manifest = CopyManuals();
        await ReplaceInFileAsync("manuals.json", "\"slug\": \"manual\"", "\"slug\": \"guide\"");

        await PostgresFixture.SeedAsync(_database, manualsPath: manifest);

        var after = await ReadChunksAsync();
        Assert.Empty(before.Select(c => c.Id).Intersect(after.Select(c => c.Id)));
        Assert.Equal(before.Select(c => c.SourceKey.Replace("/manual#", "/guide#")), after.Select(c => c.SourceKey));
    }

    [Theory]
    [InlineData("\"TrackPro-X2\"", "\"TrackPro-X9\"", "TrackPro-X9")]
    [InlineData("trackpro-x2-manual.md", "missing.md", "missing.md")]
    public async Task A_wrong_manifest_fails_before_anything_is_written(string oldText, string newText, string message)
    {
        var manifest = CopyManuals();
        await ReplaceInFileAsync("manuals.json", oldText, newText);

        var exception = await Assert.ThrowsAsync<SeedException>(() =>
            PostgresFixture.SeedAsync(_database, manualsPath: manifest));

        Assert.Contains(message, exception.Message);
        await AssertDatabaseWasNotCreatedAsync();
    }

    [Fact]
    public async Task A_manual_listed_twice_fails_before_anything_is_written()
    {
        var manifest = CopyManuals();
        // Different slugs, so the source keys do not clash.
        await File.WriteAllTextAsync(
            manifest,
            """
            [
              {"file":"trackpro-x2-manual.md","device_model":"TrackPro-X2","kind":"Manual","slug":"a","title":"A"},
              {"file":"trackpro-x2-manual.md","device_model":"TrackPro-X2","kind":"Manual","slug":"b","title":"B"}
            ]
            """,
            Cancel);

        var exception = await Assert.ThrowsAsync<SeedException>(() =>
            PostgresFixture.SeedAsync(_database, manualsPath: manifest));

        Assert.Contains("listed more than once", exception.Message);
        await AssertDatabaseWasNotCreatedAsync();
    }

    [Fact]
    public async Task A_missing_embedding_fails_before_anything_is_written()
    {
        var options = new EmbeddingOptions("fake", FakeEmbeddings.Dimensions, Path.Combine(_folder.FullName, "none.json"));
        using var emptyCache = new CachedEmbeddingGenerator(EmbeddingCache.Load(options), options, inner: null);

        await Assert.ThrowsAsync<EmbeddingException>(() =>
            PostgresFixture.SeedAsync(_database, generator: emptyCache));

        await AssertDatabaseWasNotCreatedAsync();
    }

    private async Task AssertDatabaseWasNotCreatedAsync()
    {
        await using var db = PostgresFixture.CreateContext(_database);
        Assert.False(await db.Database.CanConnectAsync(Cancel));
    }

    private async Task<List<(int Id, string SourceKey)>> ReadChunksAsync()
    {
        await using var db = PostgresFixture.CreateContext(_database);
        var chunks = await db.ManualChunks.OrderBy(c => c.Ordinal).ToListAsync(Cancel);
        return chunks.Select(c => (c.Id, c.SourceKey)).ToList();
    }

    /// <summary>Copies the manuals to a temporary folder and returns the path of the manifest.</summary>
    private string CopyManuals()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "manuals")))
        {
            File.Copy(file, Path.Combine(_folder.FullName, Path.GetFileName(file)));
        }

        return Path.Combine(_folder.FullName, "manuals.json");
    }

    private async Task ReplaceInFileAsync(string file, string oldText, string newText)
    {
        var path = Path.Combine(_folder.FullName, file);
        var text = await File.ReadAllTextAsync(path, Cancel);
        Assert.Contains(oldText, text);
        await File.WriteAllTextAsync(path, text.Replace(oldText, newText), Cancel);
    }
}
