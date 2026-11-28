using System.Net.Http.Headers;
using System.Text.Json;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var envConnection = Environment.GetEnvironmentVariable("EGPOS_DB_CONNECTION");
var configuredConnectionString = envConnection ?? builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(configuredConnectionString))
    throw new InvalidOperationException("Database connection string is missing. Set EGPOS_DB_CONNECTION.");

var supabaseUrl = (Environment.GetEnvironmentVariable("SUPABASE_URL") ?? builder.Configuration["Supabase:Url"])?.TrimEnd('/');
var supabaseAnonKey = Environment.GetEnvironmentVariable("SUPABASE_ANON_KEY") ?? builder.Configuration["Supabase:AnonKey"];
if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseAnonKey))
    throw new InvalidOperationException("Supabase Auth configuration is missing. Set SUPABASE_URL and SUPABASE_ANON_KEY.");

var connectionString = BuildNpgsqlConnectionString(configuredConnectionString);
var parsedSettings = new NpgsqlConnectionStringBuilder(connectionString);
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddHttpClient("SupabaseAuth", client => client.BaseAddress = new Uri(supabaseUrl + "/"));
builder.Services.AddOpenApi();

var app = builder.Build();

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
    });
}

// Read-only menu endpoint. The access token is verified by Supabase Auth and the
// user's active app_users record and menu.manage permission are checked server-side.
app.MapGet("/api/menu/products", async (
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    CancellationToken ct) =>
{
    if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization) ||
        !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
        string.IsNullOrWhiteSpace(authorization.Parameter))
        return Results.Unauthorized();

    using var authRequest = new HttpRequestMessage(HttpMethod.Get, "auth/v1/user");
    authRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorization.Parameter);
    authRequest.Headers.Add("apikey", supabaseAnonKey);

    using var authResponse = await clients.CreateClient("SupabaseAuth").SendAsync(authRequest, ct);
    if (!authResponse.IsSuccessStatusCode)
        return Results.Unauthorized();

    using var authJson = await JsonDocument.ParseAsync(await authResponse.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    if (!authJson.RootElement.TryGetProperty("id", out var idElement) ||
        !Guid.TryParse(idElement.GetString(), out var authUserId))
        return Results.Unauthorized();

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var permissionCommand = new NpgsqlCommand("""
        SELECT u.organization_id
        FROM public.app_users u
        WHERE u.id = @user_id
          AND u.is_active = TRUE
          AND EXISTS (
              SELECT 1
              FROM public.user_roles ur
              JOIN public.roles r ON r.id = ur.role_id
              JOIN public.role_permissions rp ON rp.role_id = r.id
              JOIN public.permissions p ON p.id = rp.permission_id
              WHERE ur.user_id = u.id AND p.code = 'menu.manage'
          )
        LIMIT 1
        """, connection);
    permissionCommand.Parameters.AddWithValue("user_id", authUserId);
    var organizationValue = await permissionCommand.ExecuteScalarAsync(ct);
    if (organizationValue is not Guid organizationId)
        return Results.Forbid();

    await using var productsCommand = new NpgsqlCommand("""
        SELECT p.id, p.name, p.sku, p.sale_price, p.tax_rate, p.is_available,
               p.menu_category_id, c.name AS category_name, p.prep_station_id
        FROM public.products p
        LEFT JOIN public.menu_categories c ON c.id = p.menu_category_id
        WHERE p.organization_id = @organization_id
        ORDER BY c.sort_order NULLS LAST, p.name
        """, connection);
    productsCommand.Parameters.AddWithValue("organization_id", organizationId);

    var products = new List<object>();
    await using var reader = await productsCommand.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        products.Add(new
        {
            id = reader.GetGuid(0),
            name = reader.GetString(1),
            sku = reader.IsDBNull(2) ? null : reader.GetString(2),
            salePrice = reader.GetDecimal(3),
            taxRate = reader.GetDecimal(4),
            isAvailable = reader.GetBoolean(5),
            categoryId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6),
            categoryName = reader.IsDBNull(7) ? null : reader.GetString(7),
            prepStationId = reader.IsDBNull(8) ? (Guid?)null : reader.GetGuid(8)
        });
    }

    return Results.Ok(products);
});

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
        return Results.Json(new { title = "Database connection failed", detail, status = StatusCodes.Status503ServiceUnavailable }, statusCode: 503);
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
