using System.Text.Json.Serialization;
using FieldDesk.Api.Data;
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
builder.Services.AddSingleton(EmbeddingsCommand.GetOptions);
builder.Services.AddSingleton(services => EmbeddingCache.Load(services.GetRequiredService<EmbeddingOptions>()));
// Cache only, even if a key is configured. Only the "embeddings" command calls Gemini.
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(services => new CachedEmbeddingGenerator(
    services.GetRequiredService<EmbeddingCache>(), services.GetRequiredService<EmbeddingOptions>(), inner: null));

builder.Services.AddOpenApi();
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// In Development a malformed request throws by default. Return a plain 400 in every environment.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

var app = builder.Build();

if (args is ["seed", ..])
{
    return await SeedCommand.RunAsync(app);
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

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/health", async (FieldDeskDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "healthy" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
app.MapTicketEndpoints();

app.Run();
return 0;
