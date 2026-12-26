using System.Text.Json;
using System.Text.Json.Serialization;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Devices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace FieldDesk.Tests;

/// <summary>Runs the real API in memory against the given database. With a chat client, the agent can run too.</summary>
public sealed class ApiFactory(string connectionString, string environment = "Development", IChatClient? chat = null,
    IInterceptor? interceptor = null, IDeviceGateway? gateway = null, string? webRoot = null)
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
        if (webRoot is not null)
        {
            builder.UseWebRoot(webRoot);
        }

        if (interceptor is not null)
        {
            builder.ConfigureTestServices(services => services
                .ConfigureDbContext<FieldDeskDbContext>(options => options.AddInterceptors(interceptor)));
        }

        if (gateway is not null)
        {
            builder.ConfigureTestServices(services => services.AddSingleton(gateway));
        }

        if (chat is not null)
        {
            builder.ConfigureTestServices(services => services
                .AddSingleton(chat)
                .AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddings()));
        }
    }
}
