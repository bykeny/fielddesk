using FieldDesk.Api.Features.Seeding;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Knowledge;

/// <summary>Handles "dotnet run -- embeddings", the only command that calls Gemini and writes the cache file.</summary>
public static class EmbeddingsCommand
{
    public static async Task<int> RunAsync(WebApplication app)
    {
        try
        {
            var options = app.Services.GetRequiredService<EmbeddingOptions>();
            var manuals = await ManualLibrary.LoadAsync(SeedCommand.GetPath(app.Services, "Seed:ManualsPath"), default);
            var cases = await SeedData.ReadAsync<List<SeedCase>>(SeedCommand.GetPath(app.Services, "Seed:CasesPath"), default);

            var cache = EmbeddingCache.Load(options);
            using var generator = new CachedEmbeddingGenerator(
                cache, options, CreateGemini(app.Configuration["Gemini:ApiKey"], options));
            return await UpdateAsync(cache, generator, GetTexts(manuals, cases), Console.Out, Console.Error);
        }
        catch (Exception exception) when (exception is SeedException or EmbeddingException)
        {
            await Console.Error.WriteLineAsync($"Embeddings failed: {exception.Message}");
            return 1;
        }
    }

    public static EmbeddingOptions GetOptions(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        return new EmbeddingOptions(
            configuration["Embeddings:Model"] ?? throw new SeedException("Setting 'Embeddings:Model' is missing."),
            configuration.GetValue<int?>("Embeddings:Dimensions")
                ?? throw new SeedException("Setting 'Embeddings:Dimensions' is missing."),
            SeedCommand.GetPath(services, "Embeddings:CachePath"));
    }

    /// <summary>Every text that seeding and the retrieval eval need.</summary>
    public static List<string> GetTexts(IEnumerable<LoadedManual> manuals, IEnumerable<SeedCase> cases) =>
        manuals.SelectMany(m => m.Sections).Select(EmbeddingText.ForSection)
            .Concat(cases.Select(c =>
                EmbeddingText.ForQuery(EmbeddingText.TicketSearchText(c.Input.Subject, c.Input.Body))))
            .Distinct()
            .ToList();

    public static async Task<int> UpdateAsync(
        EmbeddingCache cache,
        IEmbeddingGenerator<string, Embedding<float>> generator,
        List<string> texts,
        TextWriter output,
        TextWriter error)
    {
        var missing = texts.Where(text => cache.Find(text) is null).ToList();
        var added = 0;
        try
        {
            foreach (var text in missing)
            {
                var embeddings = await generator.GenerateAsync([text]);
                cache.Add(text, embeddings[0].Vector.Span);
                // Saved after every request, so a failure or Ctrl+C never wastes quota.
                cache.Save();
                added++;
                await output.WriteLineAsync($"Embedded {added} of {missing.Count}");
            }
        }
        // ApiException, the SDK's error type, is an HttpRequestException too. A timeout is an OperationCanceledException.
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            var reason = exception switch
            {
                ApiException { StatusCode: 429 } => "Gemini's rate limit was reached and waiting did not help.",
                OperationCanceledException => "Gemini did not answer in time.",
                _ => $"The request to Gemini failed: {exception.Message}"
            };
            await error.WriteLineAsync(
                $"{reason}\nSaved {added} of {missing.Count} missing embeddings. Run the command again to continue.");
            return 1;
        }

        var removed = cache.RemoveAllExcept(texts);
        if (removed > 0)
        {
            cache.Save();
        }

        await output.WriteLineAsync($"Added: {added}, kept: {texts.Count - added}, removed: {removed}");
        return 0;
    }

    private static IEmbeddingGenerator<string, Embedding<float>>? CreateGemini(string? apiKey, EmbeddingOptions options)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        // By default the SDK does not retry and has no timeout, so a stalled request would hang forever.
        var http = new HttpOptions
        {
            // Milliseconds, for each attempt.
            Timeout = 30_000,
            // Waits of about 10, 20 and 40 seconds outlast a per-minute limit.
            RetryOptions = new HttpRetryOptions { Attempts = 4, InitialDelay = 10 }
        };
        // vertexAI is set here, because otherwise an environment variable could switch it on.
        return new Client(vertexAI: false, apiKey: apiKey, httpOptions: http)
            .AsIEmbeddingGenerator(options.Model, options.Dimensions);
    }
}
