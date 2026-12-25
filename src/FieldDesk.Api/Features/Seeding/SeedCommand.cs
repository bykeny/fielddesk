namespace FieldDesk.Api.Features.Seeding;

/// <summary>Handles "dotnet run -- seed" and returns the process exit code.</summary>
public static class SeedCommand
{
    public static async Task<int> RunAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();

        try
        {
            await seeder.SeedAsync(GetPath(app, "Seed:DevicesPath"), GetPath(app, "Seed:CasesPath"));
            return 0;
        }
        catch (SeedException exception)
        {
            await Console.Error.WriteLineAsync($"Seeding failed: {exception.Message}");
            return 1;
        }
    }

    // Relative paths start at the content root, which is the project folder under "dotnet run".
    private static string GetPath(WebApplication app, string key)
    {
        var path = app.Configuration[key] ?? throw new SeedException($"Setting '{key}' is missing.");
        return Path.GetFullPath(path, app.Environment.ContentRootPath);
    }
}
