using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;
using Npgsql;

namespace FieldDesk.Api.Features.Evals;

/// <summary>Handles "dotnet run -- eval --suite retrieval --out out/results.json". It never calls Gemini.</summary>
public static class EvalCommand
{
    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        if (args is not ["eval", "--suite", "retrieval", "--out", var outPath])
        {
            await Console.Error.WriteLineAsync("Usage: eval --suite retrieval --out <file>");
            return 1;
        }

        await using var scope = app.Services.CreateAsyncScope();
        try
        {
            var manuals = await ManualLibrary.LoadAsync(
                SeedCommand.GetPath(app.Services, "Seed:ManualsPath"), default);
            var cases = await SeedData.ReadAsync<List<SeedCase>>(
                SeedCommand.GetPath(app.Services, "Seed:CasesPath"), default);
            var results = await scope.ServiceProvider.GetRequiredService<RetrievalEval>()
                .RunAsync(manuals, cases, default);

            // Relative to where the user ran the command. RunWorkingDirectory in the project file makes that work.
            var path = Path.GetFullPath(outPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, RetrievalEval.ToJson(results));
            Console.WriteLine($"Wrote {results.Cases.Count} cases to {path}");
            return 0;
        }
        catch (Exception exception) when (exception is SeedException or EmbeddingException)
        {
            await Console.Error.WriteLineAsync($"Eval failed: {exception.Message}");
            return 1;
        }
        // EF Core wraps connection errors in another exception.
        catch (Exception exception) when (exception is NpgsqlException or { InnerException: NpgsqlException })
        {
            var reason = (exception as NpgsqlException ?? exception.InnerException)!.Message;
            await Console.Error.WriteLineAsync(
                $"Eval failed: {reason}\nStart the database with \"docker compose up -d db\" and run \"seed\" first.");
            return 1;
        }
    }
}
