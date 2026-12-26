using System.Text.Json.Serialization;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Devices;
using FieldDesk.Api.Features.Evals;
using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<FieldDeskDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default"), npgsql => npgsql.UseVector()));
builder.Services.AddScoped<DatabaseSeeder>();
builder.Services.AddScoped<HybridSearch>();
builder.Services.AddScoped<RetrievalEval>();
builder.Services.AddScoped<AgentTools>();
builder.Services.AddScoped<AgentRunner>();
builder.Services.AddScoped<ProposalDecisions>();
builder.Services.AddSingleton<AgentEval>();
builder.Services.AddSingleton<IDeviceGateway, SimulatedDeviceGateway>();
builder.Services.AddSingleton(EmbeddingsCommand.GetOptions);
builder.Services.AddSingleton(services => EmbeddingCache.Load(services.GetRequiredService<EmbeddingOptions>()));

// Null without a key, and for the commands that must never call Gemini.
var gemini = GeminiClient.IsAllowedFor(args) ? GeminiClient.Create(builder.Configuration["Gemini:ApiKey"]) : null;
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(services =>
{
    var options = services.GetRequiredService<EmbeddingOptions>();
    return new CachedEmbeddingGenerator(
        services.GetRequiredService<EmbeddingCache>(), options,
        gemini?.AsIEmbeddingGenerator(options.Model, options.Dimensions));
});
var agentSettings = new AgentSettings(
    builder.Configuration["Agent:Model"] ?? throw new InvalidOperationException("Setting 'Agent:Model' is missing."),
    builder.Configuration.GetValue<DateTimeOffset?>("Devices:AsOf"),
    builder.Configuration["SupportAgent:Name"]
        ?? throw new InvalidOperationException("Setting 'SupportAgent:Name' is missing."));
builder.Services.AddSingleton(agentSettings);
if (gemini is not null)
{
    builder.Services.AddSingleton(gemini.AsIChatClient(agentSettings.Model));
}

builder.Services.AddOpenApi();
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    // The web default also accepts numbers as strings. Then OpenAPI, and the web app's types, would say "number or string".
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
// In Development a malformed request throws by default. Return a plain 400 in every environment.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

var app = builder.Build();

if (args is ["seed", ..])
{
    return await SeedCommand.RunAsync(app, args);
}

if (args is ["embeddings", ..])
{
    return await EmbeddingsCommand.RunAsync(app);
}

if (args is ["eval", ..])
{
    return await EvalCommand.RunAsync(app, args);
}

// Together these give every error a ProblemDetails body: exceptions, and empty 4xx/5xx responses.
app.UseExceptionHandler();
app.UseStatusCodePages();

// The built web app. The Docker image has it in wwwroot. During development, Vite serves it instead.
var webFiles = new StaticFileOptions
{
    // The browser asks whether a file changed. Otherwise it could keep an old index.html that names deleted files.
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
};
app.UseStaticFiles(webFiles);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/health", async (FieldDeskDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "healthy" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
app.MapTicketEndpoints();
app.MapReplyEndpoints();
app.MapAgentEndpoints();
// Only the app's own pages. Any other unknown path is a mistake and gets a 404.
app.MapFallbackToFile("/", "index.html", webFiles);
app.MapFallbackToFile("/inbox/{ticketId}", "index.html", webFiles);

await AgentRecovery.RecoverAsync(app.Services);
app.Run();
return 0;
