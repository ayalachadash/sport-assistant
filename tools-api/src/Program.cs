using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ToolsApi.Catalog;
using ToolsApi.Data;
using ToolsApi.Tools;

var builder = WebApplication.CreateBuilder(args);

// Cloud Run tells the container which port to listen on.
if (Environment.GetEnvironmentVariable("PORT") is { } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// Locally: a SQLite file, no database server needed. In GCP: PostgreSQL on Cloud SQL.
var provider = builder.Configuration["Database:Provider"] ?? "sqlite";
var connection = builder.Configuration.GetConnectionString("Store") ?? "Data Source=store.db";
builder.Services.AddDbContext<StoreDb>(o =>
{
    if (provider == "postgres") o.UseNpgsql(connection);
    else o.UseSqlite(connection);
});

builder.Services.AddScoped<CatalogService>();
builder.Services.AddSingleton<ToolRegistry>();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = ToolRegistry.Json.PropertyNamingPolicy;
    o.SerializerOptions.DefaultIgnoreCondition = ToolRegistry.Json.DefaultIgnoreCondition;
    o.SerializerOptions.Encoder = ToolRegistry.Json.Encoder;
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<StoreDb>();
    await db.Database.EnsureCreatedAsync();
    await CatalogSeeder.SeedAsync(db, Path.Combine(AppContext.BaseDirectory, "Data", "catalog.json"));
}

app.MapGet("/health", async (StoreDb db, CancellationToken ct) =>
    Results.Ok(new { Status = "ok", Products = await db.Products.CountAsync(ct) }));

app.MapGet("/tools", (ToolRegistry tools) => tools.Definitions);

app.MapPost("/tools/{name}", async (
    string name, HttpRequest request, ToolRegistry tools, CatalogService catalog,
    ILogger<ToolRegistry> log, CancellationToken ct) =>
{
    if (!tools.Exists(name))
        return Results.NotFound(new { Ok = false, Error = $"Unknown tool '{name}'." });

    JsonElement args;
    try
    {
        args = request.ContentLength is 0 ? default : await JsonSerializer.DeserializeAsync<JsonElement>(request.Body, cancellationToken: ct);
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { Ok = false, Error = "Body must be JSON." });
    }

    var timer = Stopwatch.StartNew();
    try
    {
        var result = await tools.RunAsync(name, args, catalog, ct);
        log.LogInformation("Tool {Tool} ok in {Ms} ms, args {Args}", name, timer.ElapsedMilliseconds, args.ToString());
        return Results.Ok(new { Ok = true, Result = result });
    }
    catch (ToolArgumentException e)
    {
        // A 200 with ok=false: the error message goes back to the model, which can fix its arguments.
        log.LogWarning("Tool {Tool} rejected args {Args}: {Error}", name, args.ToString(), e.Message);
        return Results.Ok(new { Ok = false, Error = e.Message });
    }
});

app.Run();

public partial class Program;
