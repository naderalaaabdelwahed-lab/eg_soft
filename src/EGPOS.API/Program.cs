using EGPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

// Prefer the explicitly supplied environment variable so local secrets and
// deployment settings override any stale appsettings.json connection string.
var configuredConnectionString =
    Environment.GetEnvironmentVariable("EGPOS_DB_CONNECTION")
    ?? builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(configuredConnectionString))
{
    throw new InvalidOperationException(
        "Database connection string is missing. Set EGPOS_DB_CONNECTION.");
}

var connectionString = BuildNpgsqlConnectionString(configuredConnectionString);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.MapGet("/", () => "EGPOS API is running");

app.MapGet("/api/health/database", async (
    AppDbContext db,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var tableCount = await db.Database
            .SqlQueryRaw<int>("""
                SELECT COUNT(*)::int AS "Value"
                FROM information_schema.tables
                WHERE table_schema = 'public'
                  AND table_type = 'BASE TABLE'
                """)
            .SingleAsync(cancellationToken);

        return Results.Ok(new
        {
            status = "connected",
            database = "Supabase PostgreSQL",
            schema = "public",
            tables = tableCount
        });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Supabase database health check failed.");

        var detail = app.Environment.IsDevelopment()
            ? $"{ex.GetType().Name}: {ex.Message}"
            : "The API could not query the configured PostgreSQL database.";

        return Results.Json(new
        {
            title = "Database connection failed",
            detail,
            status = StatusCodes.Status503ServiceUnavailable
        }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.Run();

static string BuildNpgsqlConnectionString(string value)
{
    if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "postgres" && uri.Scheme != "postgresql"))
    {
        return value;
    }

    var credentials = uri.UserInfo.Split(':', 2);
    if (credentials.Length != 2 ||
        string.IsNullOrWhiteSpace(credentials[0]) ||
        string.IsNullOrWhiteSpace(credentials[1]))
    {
        throw new InvalidOperationException(
            "The PostgreSQL URL must contain both a username and password.");
    }

    var database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
    if (string.IsNullOrWhiteSpace(database))
    {
        throw new InvalidOperationException(
            "The PostgreSQL URL must contain a database name.");
    }

    var connectionBuilder = new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.IsDefaultPort ? 5432 : uri.Port,
        Database = database,
        Username = Uri.UnescapeDataString(credentials[0]),
        Password = Uri.UnescapeDataString(credentials[1]),
        SslMode = SslMode.Require
    };

    return connectionBuilder.ConnectionString;
}
