using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;
using Microsoft.Extensions.AI;
using Npgsql;

namespace FieldDesk.Api.Features.Evals;

/// <summary>
/// Handles "dotnet run -- eval --suite retrieval --out out/results.json", which never calls Gemini, and
/// "--suite smoke", which runs the agent and does.
/// </summary>
public static class EvalCommand
{
    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        (string Suite, string OutPath, string? CaseId)? options = args switch
        {
            ["eval", "--suite", "retrieval", "--out", var file] => ("retrieval", file, null),
            ["eval", "--suite", "smoke", "--out", var file] => ("smoke", file, null),
            ["eval", "--suite", "smoke", "--out", var file, "--case", var id] => ("smoke", file, id),
            ["eval", "--suite", "smoke", "--case", var id, "--out", var file] => ("smoke", file, id),
            _ => null
        };
        if (options is not var (suite, outPath, caseId))
        {
            await Console.Error.WriteLineAsync(
                "Usage: eval --suite retrieval --out <file>\n       eval --suite smoke --out <file> [--case <id>]");
            return 1;
        }

        await using var scope = app.Services.CreateAsyncScope();
        try
        {
            var manuals = await ManualLibrary.LoadAsync(
                SeedCommand.GetPath(app.Services, "Seed:ManualsPath"), default);
            var cases = await SeedData.ReadAsync<List<SeedCase>>(
                SeedCommand.GetPath(app.Services, "Seed:CasesPath"), default);
            var retrieval = scope.ServiceProvider.GetRequiredService<RetrievalEval>();

            // Relative to where the user ran the command. RunWorkingDirectory in the project file makes that work.
            var path = Path.GetFullPath(outPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (suite == "smoke")
            {
                await retrieval.CheckManualsAreCurrentAsync(manuals, default);
                return await RunAgentAsync(app, AgentEval.SelectCases(cases, caseId), path);
            }

            var results = await retrieval.RunAsync(manuals, cases, default);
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

    private static async Task<int> RunAgentAsync(WebApplication app, List<SeedCase> cases, string path)
    {
        if (app.Services.GetService<IChatClient>() is not { } gemini)
        {
            await Console.Error.WriteLineAsync(
                """
                Eval failed: the agent needs a Gemini API key. Set it once:
                  dotnet user-secrets set "Gemini:ApiKey" "<your key>" --project src/FieldDesk.Api
                """);
            return 1;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCtrlC = (_, e) =>
        {
            // Keeps the process alive until the ticket of the current case is deleted.
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCtrlC;
        try
        {
            var chat = new ThrottledChatClient(gemini, AgentEval.RequestInterval, stop.Token);
            var complete = await app.Services.GetRequiredService<AgentEval>()
                .RunAsync(cases, chat, path, Console.Out, stop.Token);
            Console.WriteLine($"Results: {path}");
            return complete ? 0 : 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCtrlC;
        }
    }
}
