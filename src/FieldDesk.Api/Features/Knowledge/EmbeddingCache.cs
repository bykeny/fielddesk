using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FieldDesk.Api.Features.Knowledge;

/// <summary>A missing or unusable embedding. The message tells the user what to do.</summary>
public class EmbeddingException(string message) : Exception(message);

/// <summary>From the "Embeddings" section of the configuration.</summary>
public record EmbeddingOptions(string Model, int Dimensions, string CachePath);

/// <summary>
/// The committed file with all embeddings (seed/embeddings.json). It maps a hash of the model, dimensions and text
/// to the vector, so it never contains the text itself.
/// </summary>
public class EmbeddingCache
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        // The default encoder writes the "+" of base64 as "\u002B".
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly EmbeddingOptions _options;

    // Sorted, so that a change to one text gives a small diff.
    private readonly SortedDictionary<string, string> _entries;

    private EmbeddingCache(EmbeddingOptions options, SortedDictionary<string, string> entries)
    {
        _options = options;
        _entries = entries;
    }

    /// <summary>A missing file gives an empty cache.</summary>
    public static EmbeddingCache Load(EmbeddingOptions options)
    {
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(options.CachePath))
        {
            try
            {
                foreach (var (key, value) in
                    JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(options.CachePath)) ?? [])
                {
                    entries.Add(key, value);
                }
            }
            catch (JsonException exception)
            {
                throw new EmbeddingException(
                    $"The embedding cache is not valid JSON: {options.CachePath}. {exception.Message}");
            }
        }

        return new EmbeddingCache(options, entries);
    }

    public float[]? Find(string text)
    {
        if (!_entries.TryGetValue(CreateKey(text), out var value))
        {
            return null;
        }

        var bytes = new byte[_options.Dimensions * sizeof(float)];
        if (!Convert.TryFromBase64String(value, bytes, out var length) || length != bytes.Length)
        {
            throw new EmbeddingException(
                $"The embedding cache has a damaged entry: {CreateKey(text)}. Delete that line and run \"embeddings\" again.");
        }

        // float32 in memory order, which is little-endian on x64 and ARM64.
        return MemoryMarshal.Cast<byte, float>(bytes).ToArray();
    }

    public void Add(string text, ReadOnlySpan<float> vector) =>
        _entries[CreateKey(text)] = Convert.ToBase64String(MemoryMarshal.AsBytes(vector));

    /// <summary>Removes the entries of all other texts and returns how many there were.</summary>
    public int RemoveAllExcept(IEnumerable<string> texts)
    {
        var unused = _entries.Keys.Except(texts.Select(CreateKey)).ToList();
        unused.ForEach(key => _entries.Remove(key));
        return unused.Count;
    }

    /// <summary>Writes a second file and then swaps it in, so stopping halfway never damages the existing cache.</summary>
    public void Save()
    {
        var temporaryPath = _options.CachePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_entries, JsonOptions) + "\n");
        File.Move(temporaryPath, _options.CachePath, overwrite: true);
    }

    private string CreateKey(string text) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{_options.Model}\n{_options.Dimensions}\n{text}")));
}
