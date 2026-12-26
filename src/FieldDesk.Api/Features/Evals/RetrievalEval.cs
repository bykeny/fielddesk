using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Evals;

// The format that evals/eval_gate.py reads.
public record EvalResults(EvalMeta Meta, List<EvalCaseResult> Cases);

public record EvalMeta(string Suite, string EmbeddingModel, int EmbeddingDimensions);

public record EvalCaseResult(string Id, RetrievalResult Retrieval);

/// <summary>Source keys, best first.</summary>
public record RetrievalResult(List<string> Returned);

/// <summary>
/// Runs the search for every eval case. It cannot see the labelled answers, because <see cref="SeedCase"/> has no
/// property for them. Only the Python gate compares the results with the labels.
/// </summary>
public class RetrievalEval(FieldDeskDbContext db, HybridSearch search, EmbeddingOptions embeddingOptions)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public async Task<EvalResults> RunAsync(
        List<LoadedManual> manuals, List<SeedCase> cases, CancellationToken cancellationToken)
    {
        await CheckManualsAreCurrentAsync(manuals, cancellationToken);

        var modelIds = await db.Devices.ToDictionaryAsync(d => d.Serial, d => d.DeviceModelId, cancellationToken);
        var results = new List<EvalCaseResult>();
        foreach (var (id, input, _) in cases)
        {
            results.Add(new EvalCaseResult(
                id, new RetrievalResult(await SearchAsync(id, input, modelIds, cancellationToken))));
        }

        return new EvalResults(
            new EvalMeta("retrieval", embeddingOptions.Model, embeddingOptions.Dimensions), results);
    }

    public static string ToJson(EvalResults results) => JsonSerializer.Serialize(results, JsonOptions);

    /// <summary>Outdated chunks would give a wrong score without any sign of it.</summary>
    public async Task CheckManualsAreCurrentAsync(List<LoadedManual> manuals, CancellationToken cancellationToken)
    {
        var storedHashes = await db.Manuals.ToDictionaryAsync(m => m.SourcePath, m => m.ContentHash, cancellationToken);
        foreach (var manual in manuals)
        {
            var currentHash = ManualChunker.ComputeContentHash(
                manual.Entry, manual.Text, embeddingOptions.Model, embeddingOptions.Dimensions);
            if (storedHashes.GetValueOrDefault(manual.Entry.File) != currentHash)
            {
                throw new SeedException(
                    $"Manual '{manual.Entry.File}' is missing or outdated in the database. Run \"seed\" first.");
            }
        }
    }

    private async Task<List<string>> SearchAsync(
        string caseId, SeedCaseInput input, Dictionary<string, int> modelIds, CancellationToken cancellationToken)
    {
        // Without a serial the app will ask the customer for it instead of searching.
        if (input.DeviceSerial is null)
        {
            return [];
        }

        if (!modelIds.TryGetValue(input.DeviceSerial, out var modelId))
        {
            throw new SeedException(
                $"Case '{caseId}' has device serial '{input.DeviceSerial}', which is not in the database.");
        }

        var found = await search.SearchAsync(
            EmbeddingText.TicketSearchText(input.Subject, input.Body), modelId, cancellationToken);
        return found.Select(r => r.SourceKey).ToList();
    }
}
