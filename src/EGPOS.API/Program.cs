using EGPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? Environment.GetEnvironmentVariable("EGPOS_DB_CONNECTION");

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Database connection string is missing.");
}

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
        var canConnect = await db.Database.CanConnectAsync(cancellationToken);

        if (!canConnect)
        {
            return Results.Json(new
            {
                title = "Database connection failed",
                detail = "PostgreSQL did not accept the connection.",
                status = StatusCodes.Status503ServiceUnavailable
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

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
