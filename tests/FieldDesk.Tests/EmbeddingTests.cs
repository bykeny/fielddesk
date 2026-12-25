using System.Text.Json;
using FieldDesk.Api.Features.Knowledge;
using Google.GenAI;
using Microsoft.Extensions.AI;

namespace FieldDesk.Tests;

public sealed class EmbeddingTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    private readonly EmbeddingOptions _options;

    public EmbeddingTests() => _options = new("test-model", 3, Path.Combine(_folder.FullName, "embeddings.json"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task A_cached_vector_is_returned_without_calling_the_inner_generator()
    {
        var cache = EmbeddingCache.Load(_options);
        cache.Add("known", [0.1f, -2.5f, 3f]);
        cache.Save();
        var inner = new FakeGenerator();
        using var generator = new CachedEmbeddingGenerator(EmbeddingCache.Load(_options), _options, inner);

        var result = await generator.GenerateAsync(["known"], cancellationToken: Cancel);

        Assert.Equal([0.1f, -2.5f, 3f], Assert.Single(result).Vector.ToArray());
        Assert.Empty(inner.Requests);
    }

    [Fact]
    public async Task A_miss_without_a_key_fails_and_says_what_to_run()
    {
        using var generator = new CachedEmbeddingGenerator(EmbeddingCache.Load(_options), _options, inner: null);

        var exception = await Assert.ThrowsAsync<EmbeddingException>(() =>
            generator.GenerateAsync(["private text"], cancellationToken: Cancel));

        Assert.Contains("dotnet user-secrets set \"Gemini:ApiKey\"", exception.Message);
        Assert.Contains("dotnet run --project src/FieldDesk.Api -- embeddings", exception.Message);
        Assert.DoesNotContain("private text", exception.Message);
    }

    [Fact]
    public async Task Misses_are_sent_one_text_per_request()
    {
        var inner = new FakeGenerator();
        using var generator = new CachedEmbeddingGenerator(EmbeddingCache.Load(_options), _options, inner);

        var result = await generator.GenerateAsync(["one", "two"], cancellationToken: Cancel);

        Assert.Equal(2, result.Count);
        Assert.Equal([["one"], ["two"]], inner.Requests);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(0, 3)]
    public async Task A_response_with_the_wrong_shape_fails(int vectors, int dimensions)
    {
        var inner = new FakeGenerator { Vectors = vectors, Dimensions = dimensions };
        using var generator = new CachedEmbeddingGenerator(EmbeddingCache.Load(_options), _options, inner);

        await Assert.ThrowsAsync<EmbeddingException>(() => generator.GenerateAsync(["one"], cancellationToken: Cancel));
    }

    [Fact]
    public void A_different_model_or_dimension_does_not_find_the_vector()
    {
        var cache = EmbeddingCache.Load(_options);
        cache.Add("known", [1, 2, 3]);
        cache.Save();

        Assert.NotNull(EmbeddingCache.Load(_options).Find("known"));
        Assert.Null(EmbeddingCache.Load(_options with { Model = "other" }).Find("known"));
        Assert.Null(EmbeddingCache.Load(_options with { Dimensions = 4 }).Find("known"));
    }

    [Fact]
    public async Task Update_adds_keeps_and_removes_and_writes_sorted_keys_without_the_text()
    {
        var cache = EmbeddingCache.Load(_options);
        cache.Add("kept", [1, 2, 3]);
        cache.Add("unused", [1, 2, 3]);

        var (exitCode, output, _) = await UpdateAsync(cache, new FakeGenerator(), ["kept", "new one", "new two"]);

        Assert.Equal(0, exitCode);
        Assert.Contains("Added: 2, kept: 1, removed: 1", output);
        var json = await File.ReadAllTextAsync(_options.CachePath, Cancel);
        var keys = JsonSerializer.Deserialize<Dictionary<string, string>>(json)!.Keys.ToList();
        Assert.Equal(3, keys.Count);
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
        Assert.DoesNotContain("new one", json);
        Assert.DoesNotContain('\r', json);
    }

    [Fact]
    public async Task After_a_rate_limit_the_next_run_continues_where_the_last_one_stopped()
    {
        List<string> texts = ["one", "two", "three"];
        var limited = new FakeGenerator { FailAfter = 2 };

        var (exitCode, _, error) = await UpdateAsync(EmbeddingCache.Load(_options), limited, texts);

        Assert.Equal(1, exitCode);
        Assert.Contains("rate limit", error);
        Assert.Contains("Saved 2 of 3", error);

        var next = new FakeGenerator();
        (exitCode, _, _) = await UpdateAsync(EmbeddingCache.Load(_options), next, texts);

        Assert.Equal(0, exitCode);
        Assert.Equal([["three"]], next.Requests);
    }

    [Fact]
    public async Task A_timeout_reports_what_was_saved()
    {
        var stalled = new FakeGenerator { FailAfter = 1, Failure = new TaskCanceledException("timeout") };

        var (exitCode, _, error) = await UpdateAsync(EmbeddingCache.Load(_options), stalled, ["one", "two"]);

        Assert.Equal(1, exitCode);
        Assert.Contains("did not answer in time", error);
        Assert.Contains("Saved 1 of 2", error);
        Assert.NotNull(EmbeddingCache.Load(_options).Find("one"));
    }

    [Fact]
    public void A_save_that_fails_halfway_keeps_the_existing_file()
    {
        var cache = EmbeddingCache.Load(_options);
        cache.Add("old", [1, 2, 3]);
        cache.Save();
        Assert.False(File.Exists(_options.CachePath + ".tmp"));

        // A folder with the temporary file's name makes the write fail before the swap.
        Directory.CreateDirectory(_options.CachePath + ".tmp");
        cache.Add("new", [1, 2, 3]);
        Assert.ThrowsAny<Exception>(cache.Save);

        var reloaded = EmbeddingCache.Load(_options);
        Assert.NotNull(reloaded.Find("old"));
        Assert.Null(reloaded.Find("new"));
    }

    private async Task<(int ExitCode, string Output, string Error)> UpdateAsync(
        EmbeddingCache cache, FakeGenerator inner, List<string> texts)
    {
        using var generator = new CachedEmbeddingGenerator(cache, _options, inner);
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await EmbeddingsCommand.UpdateAsync(cache, generator, texts, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private sealed class FakeGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string[]> Requests { get; } = [];
        public int Vectors { get; init; } = 1;
        public int Dimensions { get; init; } = 3;
        public int FailAfter { get; init; } = int.MaxValue;
        public Exception Failure { get; init; } = new ApiException("Quota exceeded", 429);

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options, CancellationToken cancellationToken)
        {
            if (Requests.Count == FailAfter)
            {
                throw Failure;
            }

            Requests.Add(values.ToArray());
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(
                Enumerable.Range(0, Vectors).Select(_ => new Embedding<float>(new float[Dimensions]))));
        }

        public object? GetService(Type serviceType, object? serviceKey) => null;

        public void Dispose()
        {
        }
    }
}
