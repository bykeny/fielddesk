using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Seeding;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<FieldDeskDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default"), npgsql => npgsql.UseVector()));
builder.Services.AddScoped<DatabaseSeeder>();

var app = builder.Build();

if (args is ["seed", ..])
{
    return await SeedCommand.RunAsync(app);
}

app.Run();
return 0;
