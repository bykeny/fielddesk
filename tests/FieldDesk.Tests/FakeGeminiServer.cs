using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace FieldDesk.Tests;

/// <summary>
/// A local server that answers like Gemini, so a test can use the real Google.GenAI client without calling Google.
/// </summary>
public sealed class FakeGeminiServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeGeminiServer(WebApplication app) => _app = app;

    public string Url => _app.Urls.Single();

    /// <summary>The body of every request, in order.</summary>
    public List<JsonNode> Requests { get; } = [];

    public static async Task<FakeGeminiServer> StartAsync(string response, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var server = new FakeGeminiServer(app);
        app.MapFallback(async (HttpRequest request) =>
        {
            server.Requests.Add((await JsonNode.ParseAsync(request.Body))!);
            return Results.Text(response, "application/json");
        });
        await app.StartAsync(cancellationToken);
        return server;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
