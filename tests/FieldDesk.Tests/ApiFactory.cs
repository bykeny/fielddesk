using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FieldDesk.Tests;

/// <summary>Runs the real API in memory against the given database.</summary>
public sealed class ApiFactory(string connectionString, string environment = "Development")
    : WebApplicationFactory<Program>
{
    /// <summary>Reads responses the way the API writes them, with enums as text.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:Default", connectionString);
        // Development loads the developer's user secrets. Without this, tests could call Gemini with a real key.
        builder.UseSetting("Gemini:ApiKey", "");
    }
}
