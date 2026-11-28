using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var envConnection = Environment.GetEnvironmentVariable("EGPOS_DB_CONNECTION");
var configuredConnectionString = envConnection
    ?? builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(configuredConnectionString))
{
    throw new InvalidOperationException("Database connection string is missing. Set EGPOS_DB_CONNECTION.");
}

var connectionString = BuildNpgsqlConnectionString(configuredConnectionString);
var parsedSettings = new NpgsqlConnectionStringBuilder(connectionString);

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddOpenApi();

var app = builder.Build();

// Supabase's existing public schema is the source of truth.
// The API deliberately does not run EF migrations or create parallel POS tables.

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    app.MapGet("/api/diagnostics/connection", () => Results.Ok(new
    {
        source = envConnection is not null ? "EGPOS_DB_CONNECTION environment variable" : "appsettings configuration",
        host = parsedSettings.Host,
        port = parsedSettings.Port,
        database = parsedSettings.Database,
        username = parsedSettings.Username,
        sslMode = parsedSettings.SslMode.ToString(),
        passwordPresent = !string.IsNullOrEmpty(parsedSettings.Password)
    }));

    app.MapGet("/api/diagnostics/database-login", async (NpgsqlDataSource dataSource, CancellationToken ct) =>
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var command = new NpgsqlCommand("SELECT current_user, current_database()", connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            return Results.Ok(new { status = "connected", currentUser = reader.GetString(0), database = reader.GetString(1) });
        }
        catch (NpgsqlException ex)
        {
            return Results.Json(new { status = "failed", sqlState = ex.SqlState, error = ex.Message }, statusCode: 503);
        }
        catch (Exception ex)
        {
            return Results.Json(new { status = "failed", error = ex.Message }, statusCode: 503);
        }
    });
}

app.UseHttpsRedirection();
app.MapGet("/", () => Results.Ok(new { application = "EG SOFT", service = "API", status = "running" }));

app.MapGet("/api/health/database", async (NpgsqlDataSource dataSource, ILogger<Program> logger, CancellationToken ct) =>
{
    try
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT
                (SELECT COUNT(*)::int FROM information_schema.tables
                 WHERE table_schema = 'public' AND table_type = 'BASE TABLE') AS table_count,
                (SELECT COUNT(*)::int FROM public.products WHERE is_available = TRUE) AS active_products,
                (SELECT COUNT(*)::int FROM public.menu_categories WHERE is_active = TRUE) AS active_categories,
                (SELECT COUNT(*)::int FROM public.dining_tables WHERE is_active = TRUE) AS active_tables
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);

        return Results.Ok(new
        {
            status = "connected",
            database = "Supabase PostgreSQL",
            schema = "public",
            tables = reader.GetInt32(0),
            activeProducts = reader.GetInt32(1),
            activeCategories = reader.GetInt32(2),
            activeTables = reader.GetInt32(3)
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
        }, statusCode: 503);
    }
});

app.Run();

static string BuildNpgsqlConnectionString(string value)
{
    if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "postgres" && uri.Scheme != "postgresql"))
        return value;

    var credentials = uri.UserInfo.Split(':', 2);
    if (credentials.Length != 2 || string.IsNullOrWhiteSpace(credentials[0]) || string.IsNullOrWhiteSpace(credentials[1]))
        throw new InvalidOperationException("The PostgreSQL URL must contain both a username and password.");

    var database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
    if (string.IsNullOrWhiteSpace(database))
        throw new InvalidOperationException("The PostgreSQL URL must contain a database name.");

    return new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.IsDefaultPort ? 5432 : uri.Port,
        Database = database,
        Username = Uri.UnescapeDataString(credentials[0]),
        Password = Uri.UnescapeDataString(credentials[1]),
        SslMode = SslMode.Require
    }.ConnectionString;
}
