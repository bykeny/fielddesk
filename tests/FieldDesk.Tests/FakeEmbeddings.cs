using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;

namespace FieldDesk.Tests;

/// <summary>Never calls Gemini. Texts get a fixed vector from their hash, unless a test chooses one.</summary>
public sealed class FakeEmbeddings(Func<string, float[]?>? choose = null) : IEmbeddingGenerator<string, Embedding<float>>
{
    public const int Dimensions = 1536;

    /// <summary>Two different axes have cosine distance 1, the same axis has 0.</summary>
    public static float[] Axis(int index)
    {
        var vector = new float[Dimensions];
        vector[index] = 1;
        return vector;
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options, CancellationToken cancellationToken) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(
            values.Select(text => new Embedding<float>(choose?.Invoke(text) ?? FromHash(text)))));

    public object? GetService(Type serviceType, object? serviceKey) => null;

    public void Dispose()
    {
    }

    private static float[] FromHash(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Axis(BitConverter.ToUInt16(hash) % Dimensions);
    }
}
