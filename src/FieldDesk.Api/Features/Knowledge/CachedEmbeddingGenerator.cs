using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Knowledge;

/// <summary>
/// Looks in the cache first and asks the inner generator only on a miss. Without an inner generator, a miss fails.
/// It never changes the cache: only the "embeddings" command does.
/// </summary>
public sealed class CachedEmbeddingGenerator(
    EmbeddingCache cache, EmbeddingOptions options, IEmbeddingGenerator<string, Embedding<float>>? inner)
    : IEmbeddingGenerator<string, Embedding<float>>
{
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? generationOptions = null,
        CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var text in values)
        {
            result.Add(cache.Find(text) is { } vector
                ? new Embedding<float>(vector)
                : await GenerateOneAsync(text, generationOptions, cancellationToken));
        }

        return result;
    }

    // One text per request, because gemini-embedding-2 can merge several texts into a single vector.
    private async Task<Embedding<float>> GenerateOneAsync(
        string text, EmbeddingGenerationOptions? generationOptions, CancellationToken cancellationToken)
    {
        if (inner is null)
        {
            // The text is not shown, because it can be a customer's message.
            throw new EmbeddingException(
                """
                An embedding is missing from the cache, and this command has no Gemini API key to create it.
                Set your key once, then add the missing embeddings:
                  dotnet user-secrets set "Gemini:ApiKey" "<your key>" --project src/FieldDesk.Api
                  dotnet run --project src/FieldDesk.Api -- embeddings
                """);
        }

        var generated = await inner.GenerateAsync([text], generationOptions, cancellationToken);
        if (generated.Count != 1 || generated[0].Vector.Length != options.Dimensions)
        {
            var lengths = string.Join(", ", generated.Select(e => e.Vector.Length));
            throw new EmbeddingException(
                $"Expected 1 vector with {options.Dimensions} values, but got {generated.Count} with [{lengths}] values.");
        }

        return generated[0];
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : inner?.GetService(serviceType, serviceKey);

    public void Dispose() => inner?.Dispose();
}
