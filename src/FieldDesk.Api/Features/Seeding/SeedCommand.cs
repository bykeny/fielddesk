using FieldDesk.Api.Features.Knowledge;

namespace FieldDesk.Api.Features.Seeding;

/// <summary>Handles "dotnet run -- seed [--reset-devices]" and returns the process exit code.</summary>
public static class SeedCommand
{
    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        bool? resetDevices = args switch
        {
            ["seed"] => false,
            ["seed", "--reset-devices"] => true,
            _ => null
        };
        if (resetDevices is null)
        {
            await Console.Error.WriteLineAsync("Usage: seed [--reset-devices]");
            return 1;
        }

        await using var scope = app.Services.CreateAsyncScope();
        try
        {
            // Inside the try, because creating the seeder reads the settings and the embedding cache.
            var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
            await seeder.SeedAsync(
                GetPath(app.Services, "Seed:DevicesPath"),
                GetPath(app.Services, "Seed:CasesPath"),
                GetPath(app.Services, "Seed:ManualsPath"),
                resetDevices.Value);
            return 0;
        }
        catch (Exception exception) when (exception is SeedException or EmbeddingException)
        {
            await Console.Error.WriteLineAsync($"Seeding failed: {exception.Message}");
            return 1;
        }
    }

    // Relative paths start at the content root, which launchSettings.json sets to the project folder.
    public static string GetPath(IServiceProvider services, string key)
    {
        var path = services.GetRequiredService<IConfiguration>()[key] ?? throw new SeedException($"Setting '{key}' is missing.");
        return Path.GetFullPath(path, services.GetRequiredService<IHostEnvironment>().ContentRootPath);
    }
}
