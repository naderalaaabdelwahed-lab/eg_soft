using System.Net.Http.Headers;
using System.Text.Json;
using System.Net.Http.Json;
using System.Threading.RateLimiting;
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
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});
builder.Services.AddOpenApi();

var app = builder.Build();

// Idempotent schema bootstrap for recipe/production tables.
// This prevents the recipes API from failing when the SQL migration hasn't been manually applied.
await using (var schemaConnection = await app.Services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync())
{
await using (var schemaCommand = new NpgsqlCommand("""
    CREATE TABLE IF NOT EXISTS public.recipes (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      output_product_id uuid NOT NULL REFERENCES public.products(id),
      name text NOT NULL,
      recipe_type text NOT NULL DEFAULT 'production' CHECK(recipe_type IN ('production','sales')),
      yield_quantity numeric NOT NULL DEFAULT 1 CHECK(yield_quantity > 0),
      notes text,
      is_active boolean NOT NULL DEFAULT true,
      created_at timestamptz NOT NULL DEFAULT now(),
      updated_at timestamptz NOT NULL DEFAULT now(),
      UNIQUE(organization_id,output_product_id,name)
    );
    CREATE TABLE IF NOT EXISTS public.recipe_components (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      recipe_id uuid NOT NULL REFERENCES public.recipes(id) ON DELETE CASCADE,
      ingredient_product_id uuid NOT NULL REFERENCES public.products(id),
      quantity numeric NOT NULL CHECK(quantity > 0),
      sort_order integer NOT NULL DEFAULT 0,
      created_at timestamptz NOT NULL DEFAULT now(),
      UNIQUE(recipe_id,ingredient_product_id)
    );
    CREATE TABLE IF NOT EXISTS public.production_batches (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      branch_id uuid NOT NULL REFERENCES public.branches(id),
      recipe_id uuid REFERENCES public.recipes(id),
      output_product_id uuid NOT NULL REFERENCES public.products(id),
      planned_quantity numeric NOT NULL CHECK(planned_quantity > 0),
      actual_quantity numeric NOT NULL CHECK(actual_quantity > 0),
      status text NOT NULL DEFAULT 'posted' CHECK(status IN ('draft','posted','cancelled')),
      notes text,
      created_by uuid,
      created_at timestamptz NOT NULL DEFAULT now(),
      posted_at timestamptz
    );
    CREATE TABLE IF NOT EXISTS public.production_batch_components (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      batch_id uuid NOT NULL REFERENCES public.production_batches(id) ON DELETE CASCADE,
      ingredient_product_id uuid NOT NULL REFERENCES public.products(id),
      planned_quantity numeric NOT NULL DEFAULT 0,
      actual_quantity numeric NOT NULL CHECK(actual_quantity >= 0),
      unit_cost numeric NOT NULL DEFAULT 0,
      created_at timestamptz NOT NULL DEFAULT now()
    );
    CREATE TABLE IF NOT EXISTS public.recipe_inventory_ledger (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      branch_id uuid NOT NULL REFERENCES public.branches(id),
      product_id uuid NOT NULL REFERENCES public.products(id),
      quantity_delta numeric NOT NULL,
      movement_type text NOT NULL CHECK(movement_type IN ('production_consumption','production_output','sale_consumption','reversal')),
      reference_type text NOT NULL,
      reference_id uuid NOT NULL,
      notes text,
      created_at timestamptz NOT NULL DEFAULT now()
    );
    CREATE INDEX IF NOT EXISTS idx_recipes_org_output ON public.recipes(organization_id,output_product_id);
    CREATE INDEX IF NOT EXISTS idx_recipe_components_recipe ON public.recipe_components(recipe_id);
    CREATE INDEX IF NOT EXISTS idx_production_batches_branch ON public.production_batches(organization_id,branch_id,created_at DESC);
    CREATE INDEX IF NOT EXISTS idx_recipe_ledger_ref ON public.recipe_inventory_ledger(reference_type,reference_id);
    CREATE TABLE IF NOT EXISTS public.suppliers (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      company_name text NOT NULL,
      contact_name text,
      phone text,
      phone2 text,
      email text,
      address text,
      tax_number text,
      supplier_type text,
      notes text,
      opening_balance numeric NOT NULL DEFAULT 0,
      is_active boolean NOT NULL DEFAULT true,
      created_at timestamptz NOT NULL DEFAULT now(),
      updated_at timestamptz NOT NULL DEFAULT now()
    );
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS company_name text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS contact_name text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS phone text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS phone2 text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS email text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS address text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS tax_number text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS supplier_type text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS notes text;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS opening_balance numeric NOT NULL DEFAULT 0;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS is_active boolean NOT NULL DEFAULT true;
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now();
    ALTER TABLE public.suppliers ADD COLUMN IF NOT EXISTS updated_at timestamptz NOT NULL DEFAULT now();
    UPDATE public.suppliers SET company_name='Supplier ' || id::text WHERE company_name IS NULL OR trim(company_name)='';
    ALTER TABLE public.suppliers ALTER COLUMN company_name SET NOT NULL;
    CREATE INDEX IF NOT EXISTS idx_suppliers_org_name ON public.suppliers(organization_id,company_name);
    CREATE TABLE IF NOT EXISTS public.pos_payments (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      order_id uuid NOT NULL REFERENCES public.orders(id) ON DELETE CASCADE,
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      branch_id uuid NOT NULL REFERENCES public.branches(id),
      payment_method text NOT NULL DEFAULT 'cash',
      amount numeric NOT NULL CHECK(amount >= 0),
      received_amount numeric NOT NULL CHECK(received_amount >= amount),
      change_amount numeric NOT NULL DEFAULT 0 CHECK(change_amount >= 0),
      created_at timestamptz NOT NULL DEFAULT now()
    );
    CREATE INDEX IF NOT EXISTS idx_pos_payments_order ON public.pos_payments(order_id,created_at DESC);
        CREATE TABLE IF NOT EXISTS public.pos_customers (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      organization_id uuid NOT NULL REFERENCES public.organizations(id) ON DELETE CASCADE,
      branch_id uuid NOT NULL REFERENCES public.branches(id) ON DELETE CASCADE,
      phone varchar(40) NOT NULL,
      customer_name varchar(160) NOT NULL CHECK (length(trim(customer_name)) > 0),
      created_at timestamptz NOT NULL DEFAULT now(),
      updated_at timestamptz NOT NULL DEFAULT now(),
      UNIQUE(organization_id,branch_id,phone)
    );
    CREATE TABLE IF NOT EXISTS public.pos_customer_addresses (
      id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
      customer_id uuid NOT NULL REFERENCES public.pos_customers(id) ON DELETE CASCADE,
      address varchar(500) NOT NULL CHECK (length(trim(address)) > 0),
      created_at timestamptz NOT NULL DEFAULT now(),
      UNIQUE(customer_id,address)
    );
    CREATE INDEX IF NOT EXISTS idx_pos_customers_phone ON public.pos_customers(organization_id,branch_id,phone);
    """, schemaConnection))
{
    await schemaCommand.ExecuteNonQueryAsync();
}
}
app.UseRouting();
app.UseRateLimiter();

// Database authentication failures (including Supabase pooler circuit-breaker responses)
// are surfaced as a temporary service outage, not an unhandled HTTP 500.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (NpgsqlException ex) when (
        ex.SqlState == "XX000" ||
        ex.Message.Contains("ECIRCUITBREAKER", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase))
    {
        var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Database connection temporarily unavailable for {Path}", context.Request.Path);
        if (!context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new
            {
                message = "قاعدة البيانات غير متاحة مؤقتًا. انتظر قليلًا ثم حاول مرة أخرى.",
                code = "database_temporarily_unavailable"
            });
        }
    }
});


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

app.MapPost("/api/auth/login", async (
    LoginRequest input,
    IHttpClientFactory clients,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(input.Email) ||
        string.IsNullOrWhiteSpace(input.Password) ||
        input.Email.Length > 320 ||
        input.Password.Length > 1024)
        return Results.BadRequest(new { message = "أدخل البريد الإلكتروني وكلمة المرور بشكل صحيح." });

    using var authRequest = new HttpRequestMessage(HttpMethod.Post, "auth/v1/token?grant_type=password");
    authRequest.Headers.Add("apikey", supabaseAnonKey);
    authRequest.Content = JsonContent.Create(new
    {
        email = input.Email.Trim(),
        password = input.Password
    });

    using var authResponse = await clients.CreateClient("SupabaseAuth").SendAsync(authRequest, ct);
    if (!authResponse.IsSuccessStatusCode)
        return Results.Unauthorized();

    using var authJson = await JsonDocument.ParseAsync(
        await authResponse.Content.ReadAsStreamAsync(ct),
        cancellationToken: ct);
    var root = authJson.RootElement;
    if (!root.TryGetProperty("access_token", out var accessTokenElement) ||
        !root.TryGetProperty("refresh_token", out var refreshTokenElement) ||
        string.IsNullOrWhiteSpace(accessTokenElement.GetString()) ||
        string.IsNullOrWhiteSpace(refreshTokenElement.GetString()))
        return Results.Unauthorized();

    var expiresIn = root.TryGetProperty("expires_in", out var expiresElement) &&
                    expiresElement.TryGetInt32(out var seconds) ? seconds : 3600;
    return Results.Ok(new
    {
        accessToken = accessTokenElement.GetString(),
        refreshToken = refreshTokenElement.GetString(),
        expiresIn,
        tokenType = "Bearer"
    });
}).RequireRateLimiting("auth-login");

app.MapPost("/api/auth/refresh", async (
    RefreshRequest input,
    IHttpClientFactory clients,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(input.RefreshToken) || input.RefreshToken.Length > 4096)
        return Results.BadRequest(new { message = "رمز الجلسة غير صالح." });

    using var authRequest = new HttpRequestMessage(HttpMethod.Post, "auth/v1/token?grant_type=refresh_token");
    authRequest.Headers.Add("apikey", supabaseAnonKey);
    authRequest.Content = JsonContent.Create(new { refresh_token = input.RefreshToken });

    using var authResponse = await clients.CreateClient("SupabaseAuth").SendAsync(authRequest, ct);
    if (!authResponse.IsSuccessStatusCode)
        return Results.Unauthorized();

    using var authJson = await JsonDocument.ParseAsync(
        await authResponse.Content.ReadAsStreamAsync(ct),
        cancellationToken: ct);
    var root = authJson.RootElement;
    if (!root.TryGetProperty("access_token", out var accessTokenElement) ||
        !root.TryGetProperty("refresh_token", out var refreshTokenElement) ||
        string.IsNullOrWhiteSpace(accessTokenElement.GetString()) ||
        string.IsNullOrWhiteSpace(refreshTokenElement.GetString()))
        return Results.Unauthorized();

    var expiresIn = root.TryGetProperty("expires_in", out var expiresElement) &&
                    expiresElement.TryGetInt32(out var seconds) ? seconds : 3600;
    return Results.Ok(new
    {
        accessToken = accessTokenElement.GetString(),
        refreshToken = refreshTokenElement.GetString(),
        expiresIn,
        tokenType = "Bearer"
    });
}).RequireRateLimiting("auth-login");

app.MapPost("/api/auth/logout", async (
    HttpRequest request,
    IHttpClientFactory clients,
    CancellationToken ct) =>
{
    if (!HasBearerToken(request) ||
        !AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization))
        return Results.Unauthorized();

    using var authRequest = new HttpRequestMessage(HttpMethod.Post, "auth/v1/logout");
    authRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorization.Parameter);
    authRequest.Headers.Add("apikey", supabaseAnonKey);

    using var authResponse = await clients.CreateClient("SupabaseAuth").SendAsync(authRequest, ct);
    return authResponse.IsSuccessStatusCode ? Results.NoContent() : Results.Unauthorized();
});

// All protected read endpoints resolve the Supabase Auth user and an explicit
// organization + branch membership before querying tenant data.
app.MapGet("/api/menu/products", async (
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null)
        return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT p.id, p.name, p.sku, p.sale_price, p.tax_rate, p.is_available,
               COALESCE(p.menu_category_id, p.item_category_id) AS category_id,
               COALESCE(mc.name, ic.name) AS category_name, p.prep_station_id
        FROM public.products p
        LEFT JOIN public.menu_categories mc
          ON mc.id = p.menu_category_id AND mc.organization_id = p.organization_id
        LEFT JOIN public.item_categories ic
          ON ic.id = p.item_category_id AND ic.organization_id = p.organization_id
        WHERE p.organization_id = @organization_id
          AND p.is_available = TRUE
        ORDER BY COALESCE(mc.sort_order, ic.sort_order) NULLS LAST, p.name
        """, connection);
    command.Parameters.AddWithValue("organization_id", context.OrganizationId);

    var products = new List<object>();
    await using var reader = await command.ExecuteReaderAsync(ct);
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

app.MapGet("/api/menu/categories", async (
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null)
        return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT id, parent_id, name, sort_order
        FROM public.menu_categories
        WHERE organization_id = @organization_id AND is_active = TRUE
        ORDER BY sort_order, name
        """, connection);
    command.Parameters.AddWithValue("organization_id", context.OrganizationId);

    var categories = new List<object>();
    await using var reader = await command.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        categories.Add(new
        {
            id = reader.GetGuid(0),
            parentId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1),
            name = reader.GetString(2),
            sortOrder = reader.GetInt32(3)
        });
    }

    return Results.Ok(categories);
});


app.MapGet("/api/menu/stations", async (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
 if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("SELECT id,name,station_type,sort_order FROM public.prep_stations WHERE organization_id=@org AND (branch_id IS NULL OR branch_id=@branch) AND is_active=true ORDER BY sort_order,name",connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);
 while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1),type=reader.GetString(2),sortOrder=reader.GetInt32(3)});
 return Results.Ok(rows);
});
app.MapGet("/api/menu/categories/manage", async (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);
 if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("SELECT c.id,c.name,c.description,c.sort_order,c.is_active,c.prep_station_id,s.name FROM public.menu_categories c LEFT JOIN public.prep_stations s ON s.id=c.prep_station_id WHERE c.organization_id=@org ORDER BY c.sort_order,c.name",connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);
 while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1),description=reader.IsDBNull(2)?null:reader.GetString(2),sortOrder=reader.GetInt32(3),isActive=reader.GetBoolean(4),stationId=reader.IsDBNull(5)?(Guid?)null:reader.GetGuid(5),stationName=reader.IsDBNull(6)?null:reader.GetString(6)});
 return Results.Ok(rows);
});
app.MapPost("/api/menu/categories/manage", async (MenuCategoryInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);
 if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name))return Results.BadRequest(new{message="اسم القسم مطلوب"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("INSERT INTO public.menu_categories(organization_id,name,description,sort_order,is_active,prep_station_id) VALUES(@org,@name,@desc,@sort,true,@station) RETURNING id",connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("desc",(object?)input.Description??DBNull.Value);command.Parameters.AddWithValue("sort",input.SortOrder);command.Parameters.AddWithValue("station",(object?)input.PrepStationId??DBNull.Value);
 return Results.Ok(new{id=await command.ExecuteScalarAsync(ct)});
});
app.MapPut("/api/menu/categories/manage/{id:guid}", async (Guid id,MenuCategoryInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);
 if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name))return Results.BadRequest(new{message="اسم القسم مطلوب"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("UPDATE public.menu_categories SET name=@name,description=@desc,sort_order=@sort,is_active=@active,prep_station_id=@station WHERE id=@id AND organization_id=@org",connection);
 command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("desc",(object?)input.Description??DBNull.Value);command.Parameters.AddWithValue("sort",input.SortOrder);command.Parameters.AddWithValue("active",input.IsActive);command.Parameters.AddWithValue("station",(object?)input.PrepStationId??DBNull.Value);
 return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});


app.MapPost("/api/menu/stations/manage", async (MenuStationInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name))return Results.BadRequest(new{message="اسم محطة التحضير مطلوب"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("INSERT INTO public.prep_stations(organization_id,branch_id,name,station_type,sort_order,is_active) VALUES(@org,@branch,@name,@type,@sort,true) RETURNING id",connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("type",string.IsNullOrWhiteSpace(input.Type)?"custom":input.Type.Trim());command.Parameters.AddWithValue("sort",input.SortOrder);
 return Results.Ok(new{id=await command.ExecuteScalarAsync(ct)});
});
app.MapPut("/api/menu/stations/manage/{id:guid}", async (Guid id,MenuStationInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name))return Results.BadRequest(new{message="اسم محطة التحضير مطلوب"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("UPDATE public.prep_stations SET name=@name,station_type=@type,sort_order=@sort WHERE id=@id AND organization_id=@org AND (branch_id=@branch OR branch_id IS NULL)",connection);
 command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("type",string.IsNullOrWhiteSpace(input.Type)?"custom":input.Type.Trim());command.Parameters.AddWithValue("sort",input.SortOrder);
 return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});
app.MapDelete("/api/menu/stations/manage/{id:guid}",async(Guid id,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("UPDATE public.prep_stations SET is_active=false WHERE id=@id AND organization_id=@org AND (branch_id=@branch OR branch_id IS NULL)",connection);command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});
app.MapDelete("/api/menu/categories/manage/{id:guid}",async(Guid id,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("UPDATE public.menu_categories SET is_active=false WHERE id=@id AND organization_id=@org",connection);command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});
app.MapGet("/api/menu/products/manage",async(HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("SELECT p.id,p.name,p.sku,p.menu_category_id,COALESCE(c.name,''),p.cost_price,p.sale_price,p.tax_rate,p.track_stock,p.is_available FROM public.products p LEFT JOIN public.menu_categories c ON c.id=p.menu_category_id AND c.organization_id=p.organization_id WHERE p.organization_id=@org ORDER BY c.sort_order,c.name,p.name",connection);command.Parameters.AddWithValue("org",context.OrganizationId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1),sku=reader.IsDBNull(2)?null:reader.GetString(2),categoryId=reader.IsDBNull(3)?(Guid?)null:reader.GetGuid(3),categoryName=reader.GetString(4),cost=reader.GetDecimal(5),salePrice=reader.GetDecimal(6),taxRate=reader.GetDecimal(7),trackStock=reader.GetBoolean(8),isAvailable=reader.GetBoolean(9)});return Results.Ok(rows);
});
app.MapPost("/api/menu/products/manage",async(MenuProductInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name)||input.SalePrice<0||input.Cost<0||input.TaxRate<0||input.TaxRate>100)return Results.BadRequest(new{message="بيانات الصنف غير صحيحة"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("INSERT INTO public.products(organization_id,name,sku,menu_category_id,product_type,cost_price,sale_price,tax_rate,track_stock,is_available) VALUES(@org,@name,@sku,@category,'sellable',@cost,@sale,@tax,@track,true) RETURNING id",connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("sku",(object?)input.Sku?.Trim()??DBNull.Value);command.Parameters.AddWithValue("category",input.CategoryId);command.Parameters.AddWithValue("cost",input.Cost);command.Parameters.AddWithValue("sale",input.SalePrice);command.Parameters.AddWithValue("tax",input.TaxRate);command.Parameters.AddWithValue("track",input.TrackStock);return Results.Ok(new{id=await command.ExecuteScalarAsync(ct)});
});
app.MapPut("/api/menu/products/manage/{id:guid}",async(Guid id,MenuProductInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name)||input.SalePrice<0||input.Cost<0||input.TaxRate<0||input.TaxRate>100)return Results.BadRequest(new{message="بيانات الصنف غير صحيحة"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("UPDATE public.products SET name=@name,sku=@sku,menu_category_id=@category,cost_price=@cost,sale_price=@sale,tax_rate=@tax,track_stock=@track,is_available=@active,updated_at=now() WHERE id=@id AND organization_id=@org",connection);
 command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("sku",(object?)input.Sku?.Trim()??DBNull.Value);command.Parameters.AddWithValue("category",input.CategoryId);command.Parameters.AddWithValue("cost",input.Cost);command.Parameters.AddWithValue("sale",input.SalePrice);command.Parameters.AddWithValue("tax",input.TaxRate);command.Parameters.AddWithValue("track",input.TrackStock);command.Parameters.AddWithValue("active",input.IsAvailable);return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});
app.MapDelete("/api/menu/products/manage/{id:guid}",async(Guid id,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("UPDATE public.products SET is_available=false,updated_at=now() WHERE id=@id AND organization_id=@org",connection);command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});


// Recipes: ingredients and semi-finished items can be used as components.
app.MapGet("/api/recipes/manage", async (HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("SELECT r.id,r.name,r.output_product_id,p.name,r.recipe_type,r.yield_quantity,r.is_active FROM public.recipes r JOIN public.products p ON p.id=r.output_product_id AND p.organization_id=r.organization_id WHERE r.organization_id=@org ORDER BY r.name",connection);command.Parameters.AddWithValue("org",context.OrganizationId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1),outputProductId=reader.GetGuid(2),outputProductName=reader.GetString(3),type=reader.GetString(4),yieldQuantity=reader.GetDecimal(5),isActive=reader.GetBoolean(6)});return Results.Ok(rows);
});
app.MapGet("/api/recipes/ingredients",async(HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("SELECT id,name,product_type,cost_price FROM public.products WHERE organization_id=@org AND is_available=true ORDER BY name",connection);command.Parameters.AddWithValue("org",context.OrganizationId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1),type=reader.GetString(2),cost=reader.GetDecimal(3)});return Results.Ok(rows);
});
app.MapGet("/api/recipes/manage/{id:guid}/components",async(Guid id,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("SELECT rc.id,rc.ingredient_product_id,p.name,rc.quantity FROM public.recipe_components rc JOIN public.products p ON p.id=rc.ingredient_product_id WHERE rc.recipe_id=@id AND rc.organization_id=@org ORDER BY rc.sort_order,p.name",connection);command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),ingredientProductId=reader.GetGuid(1),ingredientName=reader.GetString(2),quantity=reader.GetDecimal(3)});return Results.Ok(rows);
});
app.MapPost("/api/recipes/manage",async(RecipeInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name)||input.YieldQuantity<=0||input.Components.Count==0||input.Components.Any(x=>x.Quantity<=0||x.IngredientProductId==input.OutputProductId))return Results.BadRequest(new{message="راجع اسم الوصفة والناتج ومكونات الوصفة"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
 await using(var command=new NpgsqlCommand("INSERT INTO public.recipes(organization_id,output_product_id,name,recipe_type,yield_quantity,notes) VALUES(@org,@output,@name,@type,@yield,@notes) RETURNING id",connection,tx)){command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("output",input.OutputProductId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("type",input.Type);command.Parameters.AddWithValue("yield",input.YieldQuantity);command.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);var recipeId=(Guid)(await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Recipe insert did not return an ID."));foreach(var component in input.Components){await using var line=new NpgsqlCommand("INSERT INTO public.recipe_components(organization_id,recipe_id,ingredient_product_id,quantity) VALUES(@org,@recipe,@ingredient,@qty)",connection,tx);line.Parameters.AddWithValue("org",context.OrganizationId);line.Parameters.AddWithValue("recipe",recipeId);line.Parameters.AddWithValue("ingredient",component.IngredientProductId);line.Parameters.AddWithValue("qty",component.Quantity);await line.ExecuteNonQueryAsync(ct);}await tx.CommitAsync(ct);return Results.Ok(new{id=recipeId});}
});
app.MapPut("/api/recipes/manage/{id:guid}",async(Guid id,RecipeInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name)||input.YieldQuantity<=0||input.Components.Count==0||input.Components.Any(x=>x.Quantity<=0||x.IngredientProductId==input.OutputProductId))return Results.BadRequest(new{message="راجع بيانات الوصفة"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
 await using(var command=new NpgsqlCommand("UPDATE public.recipes SET output_product_id=@output,name=@name,recipe_type=@type,yield_quantity=@yield,notes=@notes,updated_at=now() WHERE id=@id AND organization_id=@org",connection,tx)){command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("output",input.OutputProductId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("type",input.Type);command.Parameters.AddWithValue("yield",input.YieldQuantity);command.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);if(await command.ExecuteNonQueryAsync(ct)==0)return Results.NotFound();}
 await using(var del=new NpgsqlCommand("DELETE FROM public.recipe_components WHERE recipe_id=@id AND organization_id=@org",connection,tx)){del.Parameters.AddWithValue("id",id);del.Parameters.AddWithValue("org",context.OrganizationId);await del.ExecuteNonQueryAsync(ct);}
 foreach(var component in input.Components){await using var line=new NpgsqlCommand("INSERT INTO public.recipe_components(organization_id,recipe_id,ingredient_product_id,quantity) VALUES(@org,@recipe,@ingredient,@qty)",connection,tx);line.Parameters.AddWithValue("org",context.OrganizationId);line.Parameters.AddWithValue("recipe",id);line.Parameters.AddWithValue("ingredient",component.IngredientProductId);line.Parameters.AddWithValue("qty",component.Quantity);await line.ExecuteNonQueryAsync(ct);}
 await tx.CommitAsync(ct);return Results.Ok();
});
app.MapPost("/api/production/batches",async(ProductionInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(input.ActualQuantity<=0||input.Components.Count==0||input.Components.Any(x=>x.ActualQuantity<=0))return Results.BadRequest(new{message="أدخل ناتج ومكونات صرف صحيحة"});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
 Guid batchId;await using(var cmd=new NpgsqlCommand("INSERT INTO public.production_batches(organization_id,branch_id,recipe_id,output_product_id,planned_quantity,actual_quantity,notes,status,posted_at) VALUES(@org,@branch,@recipe,@output,@planned,@actual,@notes,'posted',now()) RETURNING id",connection,tx)){cmd.Parameters.AddWithValue("org",context.OrganizationId);cmd.Parameters.AddWithValue("branch",context.BranchId);cmd.Parameters.AddWithValue("recipe",(object?)input.RecipeId??DBNull.Value);cmd.Parameters.AddWithValue("output",input.OutputProductId);cmd.Parameters.AddWithValue("planned",input.PlannedQuantity);cmd.Parameters.AddWithValue("actual",input.ActualQuantity);cmd.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);batchId=(Guid)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Production batch insert did not return an ID."));}
 foreach(var component in input.Components){await using var line=new NpgsqlCommand("INSERT INTO public.production_batch_components(batch_id,ingredient_product_id,planned_quantity,actual_quantity,unit_cost) VALUES(@batch,@product,@planned,@actual,@cost)",connection,tx);line.Parameters.AddWithValue("batch",batchId);line.Parameters.AddWithValue("product",component.IngredientProductId);line.Parameters.AddWithValue("planned",component.PlannedQuantity);line.Parameters.AddWithValue("actual",component.ActualQuantity);line.Parameters.AddWithValue("cost",component.UnitCost);await line.ExecuteNonQueryAsync(ct);
 await using var ledger=new NpgsqlCommand("INSERT INTO public.recipe_inventory_ledger(organization_id,branch_id,product_id,quantity_delta,movement_type,reference_type,reference_id,notes) VALUES(@org,@branch,@product,@delta,'production_consumption','production_batch',@ref,@notes)",connection,tx);ledger.Parameters.AddWithValue("org",context.OrganizationId);ledger.Parameters.AddWithValue("branch",context.BranchId);ledger.Parameters.AddWithValue("product",component.IngredientProductId);ledger.Parameters.AddWithValue("delta",-component.ActualQuantity);ledger.Parameters.AddWithValue("ref",batchId);ledger.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);await ledger.ExecuteNonQueryAsync(ct);}
 await using(var outputLedger=new NpgsqlCommand("INSERT INTO public.recipe_inventory_ledger(organization_id,branch_id,product_id,quantity_delta,movement_type,reference_type,reference_id,notes) VALUES(@org,@branch,@product,@delta,'production_output','production_batch',@ref,@notes)",connection,tx)){outputLedger.Parameters.AddWithValue("org",context.OrganizationId);outputLedger.Parameters.AddWithValue("branch",context.BranchId);outputLedger.Parameters.AddWithValue("product",input.OutputProductId);outputLedger.Parameters.AddWithValue("delta",input.ActualQuantity);outputLedger.Parameters.AddWithValue("ref",batchId);outputLedger.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);await outputLedger.ExecuteNonQueryAsync(ct);}
 await tx.CommitAsync(ct);return Results.Ok(new{id=batchId,status="posted"});
});

app.MapGet("/api/dining/tables", async (
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null)
        return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT t.id, t.table_number, t.capacity,
               CASE
                   WHEN EXISTS (
                       SELECT 1 FROM public.orders o
                       WHERE o.table_id = t.id
                         AND o.organization_id = a.organization_id
                         AND o.branch_id = a.branch_id
                         AND o.order_type = 'dine_in'
                         AND o.status IN ('open','held','sent','preparing','ready')
                         AND EXISTS (SELECT 1 FROM public.order_items oi WHERE oi.order_id = o.id)
                   ) THEN 'occupied'
                   WHEN t.status = 'reserved' THEN 'reserved'
                   ELSE 'available'
               END AS status,
               a.id AS area_id, a.name AS area_name
        FROM public.dining_tables t
        JOIN public.dining_areas a ON a.id = t.area_id
        WHERE a.organization_id = @organization_id
          AND a.branch_id = @branch_id
          AND a.is_active = TRUE
          AND t.is_active = TRUE
        ORDER BY a.sort_order, t.table_number
        """, connection);
    command.Parameters.AddWithValue("organization_id", context.OrganizationId);
    command.Parameters.AddWithValue("branch_id", context.BranchId);

    var tables = new List<object>();
    await using var reader = await command.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        tables.Add(new
        {
            id = reader.GetGuid(0),
            tableNumber = reader.GetString(1),
            capacity = reader.GetInt16(2),
            status = reader.GetString(3),
            areaId = reader.GetGuid(4),
            areaName = reader.GetString(5)
        });
    }

    return Results.Ok(tables);
});


app.MapGet("/api/pos/customers/search", async (string phone, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    phone = phone.Trim();
    if (phone.Length < 3) return Results.Ok(Array.Empty<object>());
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT customer_name, phone
        FROM public.pos_customers
        WHERE organization_id=@org AND branch_id=@branch AND phone LIKE @pattern
        ORDER BY phone
        LIMIT 10
        """, connection);
    command.Parameters.AddWithValue("org", context.OrganizationId);
    command.Parameters.AddWithValue("branch", context.BranchId);
    command.Parameters.AddWithValue("pattern", "%" + phone + "%");
    var matches = new List<object>();
    await using var reader = await command.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
        matches.Add(new { name = reader.GetString(0), phone = reader.GetString(1) });
    return Results.Ok(matches);
});

app.MapGet("/api/pos/customers/by-phone/{phone}", async (string phone, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    phone = phone.Trim();
    if (phone.Length < 7 || phone.Length > 40) return Results.BadRequest(new { message = "رقم الهاتف غير صحيح." });
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    Guid customerId; string name;
    await using (var customerCommand = new NpgsqlCommand("SELECT id, customer_name FROM public.pos_customers WHERE organization_id=@org AND branch_id=@branch AND phone=@phone", connection))
    {
        customerCommand.Parameters.AddWithValue("org", context.OrganizationId);
        customerCommand.Parameters.AddWithValue("branch", context.BranchId);
        customerCommand.Parameters.AddWithValue("phone", phone);
        await using var reader = await customerCommand.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.NotFound();
        customerId = reader.GetGuid(0); name = reader.GetString(1);
    }
    var addresses = new List<object>();
    await using (var addressCommand = new NpgsqlCommand("SELECT id,address FROM public.pos_customer_addresses WHERE customer_id=@customer ORDER BY created_at", connection))
    {
        addressCommand.Parameters.AddWithValue("customer", customerId);
        await using var reader = await addressCommand.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) addresses.Add(new { id = reader.GetGuid(0), address = reader.GetString(1) });
    }
    return Results.Ok(new { id = customerId, name, phone, addresses });
});

app.MapPost("/api/pos/customers", async (PosCustomerInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    var name = input.Name?.Trim(); var phone = input.Phone?.Trim(); var address = input.Address?.Trim();
    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(phone) || phone.Length < 7 || phone.Length > 40 || string.IsNullOrWhiteSpace(address))
        return Results.BadRequest(new { message = "الاسم ورقم الهاتف والعنوان حقول إجبارية." });
    if (name.Length > 160 || address.Length > 500)
        return Results.BadRequest(new { message = "الاسم أو العنوان أطول من الحد المسموح." });
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var tx = await connection.BeginTransactionAsync(ct);
    Guid customerId;
    await using (var upsert = new NpgsqlCommand("""
        INSERT INTO public.pos_customers(organization_id,branch_id,phone,customer_name)
        VALUES(@org,@branch,@phone,@name)
        ON CONFLICT(organization_id,branch_id,phone)
        DO UPDATE SET customer_name=EXCLUDED.customer_name,updated_at=now()
        RETURNING id
        """, connection, tx))
    {
        upsert.Parameters.AddWithValue("org", context.OrganizationId);
        upsert.Parameters.AddWithValue("branch", context.BranchId);
        upsert.Parameters.AddWithValue("phone", phone);
        upsert.Parameters.AddWithValue("name", name);
        customerId = (Guid)(await upsert.ExecuteScalarAsync(ct))!;
    }
    await using (var addAddress = new NpgsqlCommand("""
        INSERT INTO public.pos_customer_addresses(customer_id,address)
        VALUES(@customer,@address)
        ON CONFLICT(customer_id,address) DO NOTHING
        """, connection, tx))
    {
        addAddress.Parameters.AddWithValue("customer", customerId);
        addAddress.Parameters.AddWithValue("address", address);
        await addAddress.ExecuteNonQueryAsync(ct);
    }
    await tx.CommitAsync(ct);
    var addresses = new List<object>();
    await using (var addressCommand = new NpgsqlCommand("SELECT id,address FROM public.pos_customer_addresses WHERE customer_id=@customer ORDER BY created_at", connection))
    {
        addressCommand.Parameters.AddWithValue("customer", customerId);
        await using var reader = await addressCommand.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) addresses.Add(new { id = reader.GetGuid(0), address = reader.GetString(1) });
    }
    return Results.Ok(new { id = customerId, name, phone, addresses });
});

app.MapGet("/api/pos/tables/{tableId:guid}/active-order", async (Guid tableId,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("""
      SELECT o.id,o.table_id,o.order_number,o.order_type,o.status,o.notes,o.subtotal,o.discount_amount,o.total_amount,o.opened_at,
             COALESCE(t.table_number,''),COALESCE(o.total_amount-o.subtotal+o.discount_amount,0),
             COALESCE((SELECT jsonb_agg(jsonb_build_object('productId',oi.product_id,'name',oi.product_name_snapshot,'quantity',oi.quantity,'price',oi.unit_price,'note',oi.notes)) FROM public.order_items oi WHERE oi.order_id=o.id),'[]'::jsonb)::text,
             COALESCE((SELECT SUM(p.amount) FROM public.pos_payments p WHERE p.order_id=o.id),0),
             COALESCE((SELECT SUM(p.received_amount) FROM public.pos_payments p WHERE p.order_id=o.id),0),
             COALESCE((SELECT SUM(p.change_amount) FROM public.pos_payments p WHERE p.order_id=o.id),0)
      FROM public.orders o
      JOIN public.dining_tables t ON t.id=o.table_id
      JOIN public.dining_areas a ON a.id=t.area_id
      WHERE o.table_id=@table AND o.organization_id=@org AND o.branch_id=@branch
        AND o.order_type='dine_in' AND o.status IN ('open','held','sent','preparing','ready')
        AND EXISTS (SELECT 1 FROM public.order_items oi WHERE oi.order_id=o.id)
        AND t.is_active=TRUE AND a.is_active=TRUE
      ORDER BY o.opened_at DESC LIMIT 1
    """,connection);
    command.Parameters.AddWithValue("table",tableId);
    command.Parameters.AddWithValue("org",context.OrganizationId);
    command.Parameters.AddWithValue("branch",context.BranchId);
    await using var reader=await command.ExecuteReaderAsync(ct);
    if(!await reader.ReadAsync(ct))return Results.NotFound();
    return Results.Ok(new {
      id=reader.GetGuid(0),tableId=reader.GetGuid(1),number=reader.GetInt64(2),orderType=reader.GetString(3),status=reader.GetString(4),
      notes=reader.IsDBNull(5)?null:reader.GetString(5),subtotal=reader.GetDecimal(6),discount=reader.GetDecimal(7),total=reader.GetDecimal(8),
      createdAt=reader.GetDateTime(9),tableNumber=reader.GetString(10),deliveryFee=reader.GetDecimal(11),
      items=JsonDocument.Parse(reader.GetString(12)).RootElement.Clone(),paymentAmount=reader.GetDecimal(13),
      receivedAmount=reader.GetDecimal(14),changeAmount=reader.GetDecimal(15)
    });
});

app.MapGet("/api/pos/orders", async (HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("""
      SELECT o.id,o.table_id,o.order_number,o.order_type,o.status,o.notes,o.subtotal,o.discount_amount,o.total_amount,o.opened_at,
             COALESCE(t.table_number,''),COALESCE(o.total_amount-o.subtotal+o.discount_amount,0),
             COALESCE((SELECT jsonb_agg(jsonb_build_object('productId',oi.product_id,'name',oi.product_name_snapshot,'quantity',oi.quantity,'price',oi.unit_price,'note',oi.notes)) FROM public.order_items oi WHERE oi.order_id=o.id),'[]'::jsonb)::text,
             COALESCE((SELECT SUM(p.amount) FROM public.pos_payments p WHERE p.order_id=o.id),0),
             COALESCE((SELECT SUM(p.received_amount) FROM public.pos_payments p WHERE p.order_id=o.id),0),
             COALESCE((SELECT SUM(p.change_amount) FROM public.pos_payments p WHERE p.order_id=o.id),0)
      FROM public.orders o LEFT JOIN public.dining_tables t ON t.id=o.table_id
      WHERE o.organization_id=@org AND o.branch_id=@branch
      ORDER BY o.opened_at DESC LIMIT 5000
    """,connection);
    command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);
    var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);
    while(await reader.ReadAsync(ct))rows.Add(new {id=reader.GetGuid(0),tableId=reader.IsDBNull(1)?(Guid?)null:reader.GetGuid(1),number=reader.GetInt64(2),orderType=reader.GetString(3),status=reader.GetString(4),notes=reader.IsDBNull(5)?null:reader.GetString(5),subtotal=reader.GetDecimal(6),discount=reader.GetDecimal(7),total=reader.GetDecimal(8),createdAt=reader.GetDateTime(9),tableNumber=reader.GetString(10),deliveryFee=reader.GetDecimal(11),items=JsonDocument.Parse(reader.GetString(12)).RootElement.Clone(),receivedAmount=reader.GetDecimal(14),changeAmount=reader.GetDecimal(15)});
    return Results.Ok(rows);
});
app.MapGet("/api/pos/sales-summary", async (DateTime? from,DateTime? to,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();

    // The report dates are calendar dates in the machine's local business timezone.
    // Convert the inclusive local date range to UTC instants before comparing with
    // orders.opened_at (a PostgreSQL timestamptz column).
    var fromLocal=DateTime.SpecifyKind((from??DateTime.Today).Date,DateTimeKind.Local);
    var toLocal=DateTime.SpecifyKind((to??DateTime.Today).Date.AddDays(1),DateTimeKind.Local);
    if(toLocal<=fromLocal)return Results.BadRequest(new { message="تاريخ نهاية الفترة يجب أن يكون مساويًا أو بعد تاريخ البداية." });
    var fromUtc=fromLocal.ToUniversalTime();
    var toUtc=toLocal.ToUniversalTime();

    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("""
      SELECT
        COALESCE(SUM(total_amount) FILTER(WHERE status <> 'cancelled'),0),
        COUNT(*) FILTER(WHERE status <> 'cancelled'),
        COALESCE(SUM(CASE WHEN order_type='delivery' AND status <> 'cancelled' THEN total_amount-subtotal+discount_amount ELSE 0 END),0),
        COUNT(*) FILTER(WHERE status='cancelled')
      FROM public.orders
      WHERE organization_id=@org AND branch_id=@branch
        AND opened_at>=@fromUtc AND opened_at<@toUtc
    """,connection);
    command.Parameters.AddWithValue("org",context.OrganizationId);
    command.Parameters.AddWithValue("branch",context.BranchId);
    command.Parameters.AddWithValue("fromUtc",fromUtc);
    command.Parameters.AddWithValue("toUtc",toUtc);
    await using var reader=await command.ExecuteReaderAsync(ct);
    await reader.ReadAsync(ct);
    return Results.Ok(new {total=reader.GetDecimal(0),orders=reader.GetInt64(1),deliveryFees=reader.GetDecimal(2),cancelled=reader.GetInt64(3)});
});

app.MapPost("/api/pos/orders", async (PosOrderInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();if(input.Items is null||input.Items.Count==0||input.Items.Any(i=>i.Quantity<=0))return Results.BadRequest();if(input.OrderType=="dine_in"&&input.TableId is null)return Results.BadRequest(new{message="لا يمكن حفظ طلب صالة بدون تحديد الطاولة."});if(input.OrderType!="dine_in"&&input.TableId is not null)return Results.BadRequest(new{message="رقم الطاولة مسموح به لطلبات الصالة فقط."});await using var connection=await dataSource.OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);decimal subtotal=0;var items=new List<(Guid id,string name,Guid? station,decimal price,int qty,string? note)>();foreach(var i in input.Items){await using var cmd=new NpgsqlCommand("SELECT id,name,prep_station_id,sale_price FROM public.products WHERE id=@id AND organization_id=@org AND is_available",connection,transaction);cmd.Parameters.AddWithValue("id",i.ProductId);cmd.Parameters.AddWithValue("org",context.OrganizationId);await using var rd=await cmd.ExecuteReaderAsync(ct);if(!await rd.ReadAsync(ct))return Results.BadRequest();var id=rd.GetGuid(0);var name=rd.GetString(1);Guid? st=rd.IsDBNull(2)?null:rd.GetGuid(2);var price=rd.GetDecimal(3);rd.Close();subtotal+=price*i.Quantity;items.Add((id,name,st,price,i.Quantity,i.Note));}if(input.Discount<0||input.Discount>subtotal||input.DeliveryFee<0)return Results.BadRequest();if(input.TableId is Guid tid){await using var check=new NpgsqlCommand("SELECT 1 FROM public.dining_tables t JOIN public.dining_areas a ON a.id=t.area_id WHERE t.id=@id AND a.organization_id=@org AND a.branch_id=@branch AND t.is_active FOR UPDATE",connection,transaction);check.Parameters.AddWithValue("id",tid);check.Parameters.AddWithValue("org",context.OrganizationId);check.Parameters.AddWithValue("branch",context.BranchId);if(await check.ExecuteScalarAsync(ct)==null)return Results.BadRequest();}long num;await using(var nc=new NpgsqlCommand("SELECT COALESCE(MAX(order_number),0)+1 FROM public.orders WHERE organization_id=@org AND branch_id=@branch",connection,transaction)){nc.Parameters.AddWithValue("org",context.OrganizationId);nc.Parameters.AddWithValue("branch",context.BranchId);num=(long)(await nc.ExecuteScalarAsync(ct)??0L);}var total=subtotal-input.Discount+input.DeliveryFee;Guid orderId; bool updatingExisting=false; if(input.TableId is Guid existingTable){await using var findOrder=new NpgsqlCommand("SELECT id,order_number FROM public.orders WHERE organization_id=@org AND branch_id=@branch AND table_id=@table AND status IN ('open','held','sent','preparing','ready') ORDER BY opened_at DESC LIMIT 1 FOR UPDATE",connection,transaction);findOrder.Parameters.AddWithValue("org",context.OrganizationId);findOrder.Parameters.AddWithValue("branch",context.BranchId);findOrder.Parameters.AddWithValue("table",existingTable);await using var findReader=await findOrder.ExecuteReaderAsync(ct);if(await findReader.ReadAsync(ct)){orderId=findReader.GetGuid(0);num=findReader.GetInt64(1);updatingExisting=true;}else orderId=Guid.Empty;findReader.Close();}else orderId=Guid.Empty;if(updatingExisting){await using(var updateOrder=new NpgsqlCommand("UPDATE public.orders SET order_type=@type,status='open',notes=@notes,subtotal=@sub,discount_amount=@discount,tax_amount=0,total_amount=@total WHERE id=@id",connection,transaction)){updateOrder.Parameters.AddWithValue("id",orderId);updateOrder.Parameters.AddWithValue("type",input.OrderType);updateOrder.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);updateOrder.Parameters.AddWithValue("sub",subtotal);updateOrder.Parameters.AddWithValue("discount",input.Discount);updateOrder.Parameters.AddWithValue("total",total);await updateOrder.ExecuteNonQueryAsync(ct);}await using(var deleteItems=new NpgsqlCommand("DELETE FROM public.order_items WHERE order_id=@order",connection,transaction)){deleteItems.Parameters.AddWithValue("order",orderId);await deleteItems.ExecuteNonQueryAsync(ct);}}else{await using(var oc=new NpgsqlCommand("INSERT INTO public.orders(organization_id,branch_id,order_number,order_type,table_id,status,notes,subtotal,discount_amount,tax_amount,total_amount) VALUES(@org,@branch,@num,@type,@table,@status,@notes,@sub,@discount,0,@total) RETURNING id",connection,transaction)){oc.Parameters.AddWithValue("org",context.OrganizationId);oc.Parameters.AddWithValue("branch",context.BranchId);oc.Parameters.AddWithValue("num",num);oc.Parameters.AddWithValue("type",input.OrderType);oc.Parameters.AddWithValue("status",input.TableId is null ? "completed" : "open");oc.Parameters.AddWithValue("table",(object?)input.TableId??DBNull.Value);oc.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);oc.Parameters.AddWithValue("sub",subtotal);oc.Parameters.AddWithValue("discount",input.Discount);oc.Parameters.AddWithValue("total",total);orderId=(Guid)(await oc.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Order insert did not return an ID."));}}foreach(var i in items){await using var ic=new NpgsqlCommand("INSERT INTO public.order_items(order_id,product_id,prep_station_id,product_name_snapshot,quantity,unit_price,discount_amount,tax_amount,line_total,notes,kitchen_status) VALUES(@order,@product,@station,@name,@qty,@price,0,0,@line,@notes,'new')",connection,transaction);ic.Parameters.AddWithValue("order",orderId);ic.Parameters.AddWithValue("product",i.id);ic.Parameters.AddWithValue("station",(object?)i.station??DBNull.Value);ic.Parameters.AddWithValue("name",i.name);ic.Parameters.AddWithValue("qty",i.qty);ic.Parameters.AddWithValue("price",i.price);ic.Parameters.AddWithValue("line",i.price*i.qty);ic.Parameters.AddWithValue("notes",(object?)i.note??DBNull.Value);await ic.ExecuteNonQueryAsync(ct);}if(input.TableId is Guid table){await using var tc=new NpgsqlCommand("UPDATE public.dining_tables SET status='occupied' WHERE id=@id",connection,transaction);tc.Parameters.AddWithValue("id",table);await tc.ExecuteNonQueryAsync(ct);}await transaction.CommitAsync(ct);return Results.Ok(new{id=orderId,orderNumber=num,total,status="open"});});
app.MapPut("/api/pos/orders/{id:guid}", async (Guid id, PosOrderInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    if (input.Items is null || input.Items.Count == 0 || input.Items.Any(i => i.Quantity <= 0))
        return Results.BadRequest(new { message = "يجب أن يحتوي الطلب على صنف واحد على الأقل." });

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var transaction = await connection.BeginTransactionAsync(ct);

    Guid? tableId;
    string orderType;
    string status;
    await using (var read = new NpgsqlCommand("""
        SELECT o.table_id, o.order_type, o.status, o.notes
        FROM public.orders o
        WHERE o.id=@id AND o.organization_id=@org AND o.branch_id=@branch
        FOR UPDATE
        """, connection, transaction))
    {
        read.Parameters.AddWithValue("id", id);
        read.Parameters.AddWithValue("org", context.OrganizationId);
        read.Parameters.AddWithValue("branch", context.BranchId);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.NotFound(new { message = "الطلب غير موجود." });
        tableId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
        orderType = reader.GetString(1);
        status = reader.GetString(2);
    }

    if (status == "cancelled")
        return Results.BadRequest(new { message = "لا يمكن تعديل طلب ملغي." });

    if (orderType == "dine_in")
    {
        if (tableId is null || status == "completed")
            return Results.BadRequest(new { message = "لا يمكن تعديل طلب الصالة بعد إغلاق الطاولة." });

        await using var tableCheck = new NpgsqlCommand("""
            SELECT t.status
            FROM public.dining_tables t
            JOIN public.dining_areas a ON a.id=t.area_id
            WHERE t.id=@table AND a.organization_id=@org AND a.branch_id=@branch AND t.is_active
            FOR UPDATE OF t
            """, connection, transaction);
        tableCheck.Parameters.AddWithValue("table", tableId.Value);
        tableCheck.Parameters.AddWithValue("org", context.OrganizationId);
        tableCheck.Parameters.AddWithValue("branch", context.BranchId);
        var tableStatus = (string?)await tableCheck.ExecuteScalarAsync(ct);
        if (tableStatus is null || tableStatus.Equals("available", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest(new { message = "الطاولة مغلقة، لا يمكن تعديل الطلب." });
    }
    else if (orderType is not ("takeaway" or "delivery"))
    {
        return Results.BadRequest(new { message = "نوع الطلب غير مدعوم للتعديل." });
    }

    if (input.OrderType != orderType || input.TableId != tableId)
        return Results.BadRequest(new { message = "لا يمكن تغيير نوع الطلب أو الطاولة أثناء التعديل." });

    decimal subtotal = 0;
    var items = new List<(Guid id, string name, Guid? station, decimal price, int quantity, string? note)>();
    foreach (var item in input.Items)
    {
        await using var productCommand = new NpgsqlCommand("""
            SELECT p.id, p.name, p.prep_station_id,
                   COALESCE((SELECT oi.unit_price FROM public.order_items oi WHERE oi.order_id=@order AND oi.product_id=p.id LIMIT 1), p.sale_price)
            FROM public.products p
            WHERE p.id=@product AND p.organization_id=@org AND p.is_available
            """, connection, transaction);
        productCommand.Parameters.AddWithValue("order", id);
        productCommand.Parameters.AddWithValue("product", item.ProductId);
        productCommand.Parameters.AddWithValue("org", context.OrganizationId);
        await using var productReader = await productCommand.ExecuteReaderAsync(ct);
        if (!await productReader.ReadAsync(ct))
            return Results.BadRequest(new { message = "أحد الأصناف غير متاح أو غير موجود." });
        var productId = productReader.GetGuid(0);
        var name = productReader.GetString(1);
        Guid? station = productReader.IsDBNull(2) ? null : productReader.GetGuid(2);
        var price = productReader.GetDecimal(3);
        await productReader.CloseAsync();
        subtotal += price * item.Quantity;
        items.Add((productId, name, station, price, item.Quantity, item.Note));
    }

    if (input.Discount < 0 || input.Discount > subtotal || input.DeliveryFee < 0)
        return Results.BadRequest(new { message = "الخصم أو رسوم التوصيل غير صحيحة." });

    var total = subtotal - input.Discount + input.DeliveryFee;
    await using (var update = new NpgsqlCommand("""
        UPDATE public.orders
        SET notes=@notes, subtotal=@subtotal, discount_amount=@discount, tax_amount=0, total_amount=@total
        WHERE id=@id AND organization_id=@org AND branch_id=@branch
        """, connection, transaction))
    {
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("org", context.OrganizationId);
        update.Parameters.AddWithValue("branch", context.BranchId);
        update.Parameters.AddWithValue("notes", (object?)input.Notes ?? DBNull.Value);
        update.Parameters.AddWithValue("subtotal", subtotal);
        update.Parameters.AddWithValue("discount", input.Discount);
        update.Parameters.AddWithValue("total", total);
        await update.ExecuteNonQueryAsync(ct);
    }

    await using (var deleteItems = new NpgsqlCommand("DELETE FROM public.order_items WHERE order_id=@id", connection, transaction))
    {
        deleteItems.Parameters.AddWithValue("id", id);
        await deleteItems.ExecuteNonQueryAsync(ct);
    }

    foreach (var item in items)
    {
        await using var insert = new NpgsqlCommand("""
            INSERT INTO public.order_items(order_id, product_id, prep_station_id, product_name_snapshot, quantity, unit_price, discount_amount, tax_amount, line_total, notes, kitchen_status)
            VALUES(@order, @product, @station, @name, @quantity, @price, 0, 0, @lineTotal, @note, 'new')
            """, connection, transaction);
        insert.Parameters.AddWithValue("order", id);
        insert.Parameters.AddWithValue("product", item.id);
        insert.Parameters.AddWithValue("station", (object?)item.station ?? DBNull.Value);
        insert.Parameters.AddWithValue("name", item.name);
        insert.Parameters.AddWithValue("quantity", item.quantity);
        insert.Parameters.AddWithValue("price", item.price);
        insert.Parameters.AddWithValue("lineTotal", item.price * item.quantity);
        insert.Parameters.AddWithValue("note", (object?)item.note ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(ct);
    }

    await transaction.CommitAsync(ct);
    return Results.Ok(new { id, total, status, message = "تم تحديث الطلب مع الاحتفاظ بسجل المدفوعات." });
});

app.MapPost("/api/pos/orders/{id:guid}/close", async (Guid id, PosCloseInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var transaction = await connection.BeginTransactionAsync(ct);
    Guid? tableId; decimal total; string status;
    await using (var read = new NpgsqlCommand("SELECT table_id,total_amount,status FROM public.orders WHERE id=@id AND organization_id=@org AND branch_id=@branch FOR UPDATE", connection, transaction))
    {
        read.Parameters.AddWithValue("id", id); read.Parameters.AddWithValue("org", context.OrganizationId); read.Parameters.AddWithValue("branch", context.BranchId);
        await using var r = await read.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return Results.NotFound(new { message = "الطلب غير موجود." });
        tableId = r.IsDBNull(0) ? null : r.GetGuid(0); total = r.GetDecimal(1); status = r.GetString(2);
    }
    if (status is "completed" or "cancelled") return Results.BadRequest(new { message = "الطلب مغلق بالفعل." });
    var received = input.AssumePaid ? total : input.ReceivedAmount;
    if (received < total) return Results.BadRequest(new { message = "المبلغ المستلم أقل من إجمالي الفاتورة." });
    await using (var payment = new NpgsqlCommand("INSERT INTO public.pos_payments(order_id,organization_id,branch_id,payment_method,amount,received_amount,change_amount) VALUES(@order,@org,@branch,@method,@amount,@received,@change)", connection, transaction))
    {
        payment.Parameters.AddWithValue("order", id); payment.Parameters.AddWithValue("org", context.OrganizationId); payment.Parameters.AddWithValue("branch", context.BranchId);
        payment.Parameters.AddWithValue("method", string.IsNullOrWhiteSpace(input.PaymentMethod) ? "cash" : input.PaymentMethod);
        payment.Parameters.AddWithValue("amount", total); payment.Parameters.AddWithValue("received", received); payment.Parameters.AddWithValue("change", received-total);
        await payment.ExecuteNonQueryAsync(ct);
    }
    await using (var close = new NpgsqlCommand("UPDATE public.orders SET status='completed',closed_at=now() WHERE id=@id", connection, transaction))
    { close.Parameters.AddWithValue("id", id); await close.ExecuteNonQueryAsync(ct); }
    if (tableId is Guid tid)
    {
        await using var free = new NpgsqlCommand("UPDATE public.dining_tables SET status='available' WHERE id=@id", connection, transaction);
        free.Parameters.AddWithValue("id", tid); await free.ExecuteNonQueryAsync(ct);
    }
    await transaction.CommitAsync(ct);
    return Results.Ok(new { status = "completed", total, receivedAmount = received, change = received-total });
});

app.MapPost("/api/pos/orders/{id:guid}/move-table", async (Guid id, PosMoveTableInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var tx = await connection.BeginTransactionAsync(ct);
    Guid oldTable;
    await using (var find = new NpgsqlCommand("SELECT table_id FROM public.orders WHERE id=@id AND organization_id=@org AND branch_id=@branch AND status IN ('open','held','sent','preparing','ready') FOR UPDATE", connection, tx))
    {
        find.Parameters.AddWithValue("id", id); find.Parameters.AddWithValue("org", context.OrganizationId); find.Parameters.AddWithValue("branch", context.BranchId);
        var v = await find.ExecuteScalarAsync(ct); if (v is not Guid g) return Results.NotFound(); oldTable = g;
    }
    if (oldTable == input.TargetTableId) return Results.BadRequest(new { message = "دي نفس الطاولة الحالية." });
    await using (var check = new NpgsqlCommand("SELECT 1 FROM public.dining_tables t JOIN public.dining_areas a ON a.id=t.area_id WHERE t.id=@target AND t.is_active AND a.organization_id=@org AND a.branch_id=@branch AND NOT EXISTS(SELECT 1 FROM public.orders o WHERE o.table_id=t.id AND o.status IN ('open','held','sent','preparing','ready'))", connection, tx))
    { check.Parameters.AddWithValue("target", input.TargetTableId); check.Parameters.AddWithValue("org", context.OrganizationId); check.Parameters.AddWithValue("branch", context.BranchId); if (await check.ExecuteScalarAsync(ct) is null) return Results.BadRequest(new { message = "الطاولة المستقبِلة غير متاحة أو عليها طلب." }); }
    await using (var update = new NpgsqlCommand("UPDATE public.orders SET table_id=@target WHERE id=@id", connection, tx))
    { update.Parameters.AddWithValue("target", input.TargetTableId); update.Parameters.AddWithValue("id", id); await update.ExecuteNonQueryAsync(ct); }
    await using (var tables = new NpgsqlCommand("UPDATE public.dining_tables SET status=CASE WHEN id=@old THEN 'available' WHEN id=@target THEN 'occupied' ELSE status END WHERE id IN (@old,@target)", connection, tx))
    { tables.Parameters.AddWithValue("old", oldTable); tables.Parameters.AddWithValue("target", input.TargetTableId); await tables.ExecuteNonQueryAsync(ct); }
    await tx.CommitAsync(ct); return Results.Ok();
});

app.MapPost("/api/pos/orders/merge", async (PosMergeInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    if (input.TargetTableId == input.SourceTableId) return Results.BadRequest(new { message = "اختار طاولتين مختلفتين." });
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var tx = await connection.BeginTransactionAsync(ct);
    Guid targetOrder; Guid sourceOrder;
    await using (var find = new NpgsqlCommand("SELECT id,table_id FROM public.orders WHERE organization_id=@org AND branch_id=@branch AND status IN ('open','held','sent','preparing','ready') AND table_id IN (@target,@source) FOR UPDATE", connection, tx))
    {
        find.Parameters.AddWithValue("org", context.OrganizationId); find.Parameters.AddWithValue("branch", context.BranchId); find.Parameters.AddWithValue("target", input.TargetTableId); find.Parameters.AddWithValue("source", input.SourceTableId);
        Guid? t=null,sid=null; await using var r=await find.ExecuteReaderAsync(ct); while(await r.ReadAsync(ct)){var oid=r.GetGuid(0);var tid=r.GetGuid(1);if(tid==input.TargetTableId)t=oid;if(tid==input.SourceTableId)sid=oid;}
        if(t is null || sid is null) return Results.BadRequest(new { message = "الدمج يتطلب وجود طلب مفتوح على الطاولتين." }); targetOrder=t.Value; sourceOrder=sid.Value;
    }
    await using (var items = new NpgsqlCommand("UPDATE public.order_items SET order_id=@target WHERE order_id=@source", connection, tx))
    { items.Parameters.AddWithValue("target", targetOrder); items.Parameters.AddWithValue("source", sourceOrder); await items.ExecuteNonQueryAsync(ct); }
    await using (var recalc = new NpgsqlCommand("UPDATE public.orders SET subtotal=(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@target),discount_amount=discount_amount+(SELECT discount_amount FROM public.orders WHERE id=@source),total_amount=(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@target)-(discount_amount+(SELECT discount_amount FROM public.orders WHERE id=@source)) WHERE id=@target", connection, tx))
    {
        recalc.Parameters.AddWithValue("target", targetOrder);
        recalc.Parameters.AddWithValue("source", sourceOrder);
        await recalc.ExecuteNonQueryAsync(ct);
    }
    await using (var remove = new NpgsqlCommand("DELETE FROM public.orders WHERE id=@source", connection, tx))
    { remove.Parameters.AddWithValue("source", sourceOrder); await remove.ExecuteNonQueryAsync(ct); }
    await using (var free = new NpgsqlCommand("UPDATE public.dining_tables SET status='available' WHERE id=@source", connection, tx))
    { free.Parameters.AddWithValue("source", input.SourceTableId); await free.ExecuteNonQueryAsync(ct); }
    await tx.CommitAsync(ct); return Results.Ok();
});

app.MapPost("/api/pos/orders/{id:guid}/items/remove", async (Guid id, PosRemoveItemInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    if (input.Quantity <= 0) return Results.BadRequest(new { message = "الكمية غير صحيحة." });
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var tx = await connection.BeginTransactionAsync(ct);
    await using (var item = new NpgsqlCommand("SELECT id,quantity FROM public.order_items WHERE order_id=@order AND product_id=@product ORDER BY created_at LIMIT 1 FOR UPDATE", connection, tx))
    {
        item.Parameters.AddWithValue("order", id); item.Parameters.AddWithValue("product", input.ProductId);
        await using var r = await item.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return Results.NotFound(new { message = "الصنف غير موجود في الفاتورة." });
        var itemId = r.GetGuid(0); var quantity = r.GetDecimal(1); r.Close();
        if (input.Quantity > quantity) return Results.BadRequest(new { message = "الكمية المطلوب حذفها أكبر من الموجودة." });
        if (input.Quantity == quantity)
        {
            await using var del = new NpgsqlCommand("DELETE FROM public.order_items WHERE id=@id", connection, tx);
            del.Parameters.AddWithValue("id", itemId); await del.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using var upd = new NpgsqlCommand("UPDATE public.order_items SET quantity=quantity-@qty,line_total=(quantity-@qty)*unit_price-discount_amount+tax_amount WHERE id=@id", connection, tx);
            upd.Parameters.AddWithValue("qty", input.Quantity); upd.Parameters.AddWithValue("id", itemId); await upd.ExecuteNonQueryAsync(ct);
        }
    }
    await using (var recalc = new NpgsqlCommand("UPDATE public.orders SET subtotal=(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@id),discount_amount=LEAST(discount_amount,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@id)),total_amount=GREATEST(0,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@id)-LEAST(discount_amount,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@id))) WHERE id=@id AND organization_id=@org AND branch_id=@branch AND status IN ('open','held','sent','preparing','ready')", connection, tx))
    { recalc.Parameters.AddWithValue("id", id); recalc.Parameters.AddWithValue("org", context.OrganizationId); recalc.Parameters.AddWithValue("branch", context.BranchId); if (await recalc.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound(); }
    await tx.CommitAsync(ct); return Results.Ok();
});

app.MapPost("/api/pos/orders/{id:guid}/items/move", async (Guid id, PosMoveItemInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    if (input.Quantity <= 0) return Results.BadRequest(new { message = "الكمية غير صحيحة." });
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var tx = await connection.BeginTransactionAsync(ct);
    Guid sourceTable; Guid? targetOrderId = null; Guid itemId; decimal itemQty; Guid productId; Guid? station; string name; decimal price; decimal itemDiscount; decimal tax; string kitchenStatus;
    await using (var source = new NpgsqlCommand("SELECT o.table_id,oi.id,oi.quantity,oi.product_id,oi.prep_station_id,oi.product_name_snapshot,oi.unit_price,oi.discount_amount,oi.tax_amount,oi.kitchen_status FROM public.orders o JOIN public.order_items oi ON oi.order_id=o.id WHERE o.id=@id AND o.organization_id=@org AND o.branch_id=@branch AND o.status IN ('open','held','sent','preparing','ready') AND oi.product_id=@product ORDER BY oi.created_at LIMIT 1 FOR UPDATE OF o,oi", connection, tx))
    {
        source.Parameters.AddWithValue("id", id); source.Parameters.AddWithValue("org", context.OrganizationId); source.Parameters.AddWithValue("branch", context.BranchId); source.Parameters.AddWithValue("product", input.ProductId);
        await using var r = await source.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return Results.NotFound(new { message = "الصنف أو الطلب غير موجود." });
        sourceTable = r.GetGuid(0); itemId = r.GetGuid(1); itemQty = r.GetDecimal(2); productId = r.GetGuid(3); station = r.IsDBNull(4) ? null : r.GetGuid(4); name = r.GetString(5); price = r.GetDecimal(6); itemDiscount = r.GetDecimal(7); tax = r.GetDecimal(8); kitchenStatus = r.GetString(9);
    }
    if (input.TargetTableId == sourceTable) return Results.BadRequest(new { message = "اختار طاولة مختلفة." });
    if (input.Quantity > itemQty) return Results.BadRequest(new { message = "الكمية المطلوب نقلها أكبر من الموجودة." });
    await using (var valid = new NpgsqlCommand("SELECT 1 FROM public.dining_tables t JOIN public.dining_areas a ON a.id=t.area_id WHERE t.id=@table AND t.is_active AND a.organization_id=@org AND a.branch_id=@branch", connection, tx))
    { valid.Parameters.AddWithValue("table", input.TargetTableId); valid.Parameters.AddWithValue("org", context.OrganizationId); valid.Parameters.AddWithValue("branch", context.BranchId); if (await valid.ExecuteScalarAsync(ct) is null) return Results.BadRequest(new { message = "الطاولة المستقبلة غير صالحة." }); }
    await using (var findTarget = new NpgsqlCommand("SELECT id FROM public.orders WHERE table_id=@table AND organization_id=@org AND branch_id=@branch AND status IN ('open','held','sent','preparing','ready') ORDER BY opened_at DESC LIMIT 1 FOR UPDATE", connection, tx))
    { findTarget.Parameters.AddWithValue("table", input.TargetTableId); findTarget.Parameters.AddWithValue("org", context.OrganizationId); findTarget.Parameters.AddWithValue("branch", context.BranchId); var value = await findTarget.ExecuteScalarAsync(ct); if (value is Guid g) targetOrderId = g; }
    if (targetOrderId is null)
    {
        long number;
        await using (var next = new NpgsqlCommand("SELECT COALESCE(MAX(order_number),0)+1 FROM public.orders WHERE organization_id=@org AND branch_id=@branch", connection, tx))
        { next.Parameters.AddWithValue("org", context.OrganizationId); next.Parameters.AddWithValue("branch", context.BranchId); number = Convert.ToInt64(await next.ExecuteScalarAsync(ct)); }
        await using (var create = new NpgsqlCommand("INSERT INTO public.orders(organization_id,branch_id,order_number,order_type,table_id,status,subtotal,discount_amount,tax_amount,total_amount) VALUES(@org,@branch,@number,'dine_in',@table,'open',0,0,0,0) RETURNING id", connection, tx))
        { create.Parameters.AddWithValue("org", context.OrganizationId); create.Parameters.AddWithValue("branch", context.BranchId); create.Parameters.AddWithValue("number", number); create.Parameters.AddWithValue("table", input.TargetTableId); targetOrderId = (Guid)(await create.ExecuteScalarAsync(ct))!; }
    }
    if (input.Quantity == itemQty)
    {
        await using var move = new NpgsqlCommand("UPDATE public.order_items SET order_id=@target WHERE id=@item", connection, tx);
        move.Parameters.AddWithValue("target", targetOrderId.Value); move.Parameters.AddWithValue("item", itemId); await move.ExecuteNonQueryAsync(ct);
    }
    else
    {
        await using (var reduce = new NpgsqlCommand("UPDATE public.order_items SET quantity=quantity-@qty,line_total=(quantity-@qty)*unit_price-discount_amount+tax_amount WHERE id=@item", connection, tx))
        { reduce.Parameters.AddWithValue("qty", input.Quantity); reduce.Parameters.AddWithValue("item", itemId); await reduce.ExecuteNonQueryAsync(ct); }
        await using (var add = new NpgsqlCommand("INSERT INTO public.order_items(order_id,product_id,prep_station_id,product_name_snapshot,quantity,unit_price,discount_amount,tax_amount,line_total,kitchen_status) VALUES(@order,@product,@station,@name,@qty,@price,0,0,@line,@status)", connection, tx))
        { add.Parameters.AddWithValue("order", targetOrderId.Value); add.Parameters.AddWithValue("product", productId); add.Parameters.AddWithValue("station", (object?)station ?? DBNull.Value); add.Parameters.AddWithValue("name", name); add.Parameters.AddWithValue("qty", input.Quantity); add.Parameters.AddWithValue("price", price); add.Parameters.AddWithValue("line", price * input.Quantity); add.Parameters.AddWithValue("status", kitchenStatus); await add.ExecuteNonQueryAsync(ct); }
    }
    foreach (var orderId in new[] { id, targetOrderId.Value })
    {
        await using var recalc = new NpgsqlCommand("UPDATE public.orders SET subtotal=(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order),discount_amount=LEAST(discount_amount,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order)),total_amount=GREATEST(0,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order)-LEAST(discount_amount,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order))) WHERE id=@order", connection, tx);
        recalc.Parameters.AddWithValue("order", orderId); await recalc.ExecuteNonQueryAsync(ct);
    }
    await using (var occupy = new NpgsqlCommand("UPDATE public.dining_tables SET status='occupied' WHERE id=@table", connection, tx))
    { occupy.Parameters.AddWithValue("table", input.TargetTableId); await occupy.ExecuteNonQueryAsync(ct); }
    await tx.CommitAsync(ct); return Results.Ok();
});

app.MapPost("/api/pos/orders/{id:guid}/items/move-batch", async (Guid id, PosMoveItemsBatchInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    if (input.Items is null || input.Items.Count == 0 || input.Items.Any(x => x.Quantity <= 0) || input.Items.Select(x => x.ProductId).Distinct().Count() != input.Items.Count)
        return Results.BadRequest(new { message = "حدد أصنافًا وكميات صحيحة بدون تكرار." });
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var tx = await connection.BeginTransactionAsync(ct);

    Guid sourceTable;
    await using (var sourceOrder = new NpgsqlCommand("SELECT table_id FROM public.orders WHERE id=@id AND organization_id=@org AND branch_id=@branch AND status IN ('open','held','sent','preparing','ready') FOR UPDATE", connection, tx))
    {
        sourceOrder.Parameters.AddWithValue("id", id); sourceOrder.Parameters.AddWithValue("org", context.OrganizationId); sourceOrder.Parameters.AddWithValue("branch", context.BranchId);
        var value = await sourceOrder.ExecuteScalarAsync(ct);
        if (value is not Guid tableId) return Results.NotFound(new { message = "الطلب الأصلي غير موجود أو مغلق." });
        sourceTable = tableId;
    }
    if (sourceTable == input.TargetTableId) return Results.BadRequest(new { message = "اختار طاولة مختلفة عن الطاولة الحالية." });
    await using (var valid = new NpgsqlCommand("SELECT 1 FROM public.dining_tables t JOIN public.dining_areas a ON a.id=t.area_id WHERE t.id=@table AND t.is_active AND a.organization_id=@org AND a.branch_id=@branch", connection, tx))
    {
        valid.Parameters.AddWithValue("table", input.TargetTableId); valid.Parameters.AddWithValue("org", context.OrganizationId); valid.Parameters.AddWithValue("branch", context.BranchId);
        if (await valid.ExecuteScalarAsync(ct) is null) return Results.BadRequest(new { message = "الطاولة المستقبلة غير صالحة." });
    }

    Guid? targetOrderId = null;
    await using (var findTarget = new NpgsqlCommand("SELECT id FROM public.orders WHERE table_id=@table AND organization_id=@org AND branch_id=@branch AND status IN ('open','held','sent','preparing','ready') ORDER BY opened_at DESC LIMIT 1 FOR UPDATE", connection, tx))
    {
        findTarget.Parameters.AddWithValue("table", input.TargetTableId); findTarget.Parameters.AddWithValue("org", context.OrganizationId); findTarget.Parameters.AddWithValue("branch", context.BranchId);
        var value = await findTarget.ExecuteScalarAsync(ct); if (value is Guid targetId) targetOrderId = targetId;
    }
    if (targetOrderId is null)
    {
        long number;
        await using (var next = new NpgsqlCommand("SELECT COALESCE(MAX(order_number),0)+1 FROM public.orders WHERE organization_id=@org AND branch_id=@branch", connection, tx))
        { next.Parameters.AddWithValue("org", context.OrganizationId); next.Parameters.AddWithValue("branch", context.BranchId); number = Convert.ToInt64(await next.ExecuteScalarAsync(ct)); }
        await using (var create = new NpgsqlCommand("INSERT INTO public.orders(organization_id,branch_id,order_number,order_type,table_id,status,subtotal,discount_amount,tax_amount,total_amount) VALUES(@org,@branch,@number,'dine_in',@table,'open',0,0,0,0) RETURNING id", connection, tx))
        { create.Parameters.AddWithValue("org", context.OrganizationId); create.Parameters.AddWithValue("branch", context.BranchId); create.Parameters.AddWithValue("number", number); create.Parameters.AddWithValue("table", input.TargetTableId); targetOrderId = (Guid)(await create.ExecuteScalarAsync(ct))!; }
    }

    foreach (var requested in input.Items)
    {
        Guid itemId; decimal availableQty; Guid productId; Guid? station; string name; decimal price; decimal tax; string kitchenStatus;
        await using (var findItem = new NpgsqlCommand("SELECT id,quantity,product_id,prep_station_id,product_name_snapshot,unit_price,tax_amount,kitchen_status FROM public.order_items WHERE order_id=@order AND product_id=@product ORDER BY created_at LIMIT 1 FOR UPDATE", connection, tx))
        {
            findItem.Parameters.AddWithValue("order", id); findItem.Parameters.AddWithValue("product", requested.ProductId);
            await using var r = await findItem.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.BadRequest(new { message = "أحد الأصناف المحددة لم يعد موجودًا في الطلب الأصلي." });
            itemId = r.GetGuid(0); availableQty = r.GetDecimal(1); productId = r.GetGuid(2); station = r.IsDBNull(3) ? null : r.GetGuid(3); name = r.GetString(4); price = r.GetDecimal(5); tax = r.GetDecimal(6); kitchenStatus = r.GetString(7);
        }
        if (requested.Quantity > availableQty) return Results.BadRequest(new { message = $"الكمية المطلوبة من {name} أكبر من الكمية الموجودة." });
        if (requested.Quantity == availableQty)
        {
            await using var move = new NpgsqlCommand("UPDATE public.order_items SET order_id=@target WHERE id=@item", connection, tx);
            move.Parameters.AddWithValue("target", targetOrderId.Value); move.Parameters.AddWithValue("item", itemId); await move.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using (var reduce = new NpgsqlCommand("UPDATE public.order_items SET quantity=quantity-@qty,line_total=(quantity-@qty)*unit_price+tax_amount WHERE id=@item", connection, tx))
            { reduce.Parameters.AddWithValue("qty", requested.Quantity); reduce.Parameters.AddWithValue("item", itemId); await reduce.ExecuteNonQueryAsync(ct); }
            await using (var add = new NpgsqlCommand("INSERT INTO public.order_items(order_id,product_id,prep_station_id,product_name_snapshot,quantity,unit_price,discount_amount,tax_amount,line_total,kitchen_status) VALUES(@order,@product,@station,@name,@qty,@price,0,@tax,@line,@status)", connection, tx))
            { add.Parameters.AddWithValue("order", targetOrderId.Value); add.Parameters.AddWithValue("product", productId); add.Parameters.AddWithValue("station", (object?)station ?? DBNull.Value); add.Parameters.AddWithValue("name", name); add.Parameters.AddWithValue("qty", requested.Quantity); add.Parameters.AddWithValue("price", price); add.Parameters.AddWithValue("tax", tax); add.Parameters.AddWithValue("line", price * requested.Quantity + tax); add.Parameters.AddWithValue("status", kitchenStatus); await add.ExecuteNonQueryAsync(ct); }
        }
    }
    foreach (var orderId in new[] { id, targetOrderId.Value })
    {
        await using var recalc = new NpgsqlCommand("UPDATE public.orders SET subtotal=(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order),discount_amount=LEAST(discount_amount,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order)),total_amount=GREATEST(0,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order)-LEAST(discount_amount,(SELECT COALESCE(SUM(line_total),0) FROM public.order_items WHERE order_id=@order))) WHERE id=@order", connection, tx);
        recalc.Parameters.AddWithValue("order", orderId); await recalc.ExecuteNonQueryAsync(ct);
    }
    await using (var occupy = new NpgsqlCommand("UPDATE public.dining_tables SET status='occupied' WHERE id=@table", connection, tx))
    { occupy.Parameters.AddWithValue("table", input.TargetTableId); await occupy.ExecuteNonQueryAsync(ct); }
    await tx.CommitAsync(ct);
    return Results.Ok(new { sourceOrderId = id, targetOrderId = targetOrderId.Value, movedItems = input.Items.Count });
});

app.MapGet("/api/dining/areas", async (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "pos.access", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("SELECT id,name,sort_order,is_active FROM public.dining_areas WHERE organization_id=@org AND branch_id=@branch ORDER BY sort_order,name", connection);
    command.Parameters.AddWithValue("org",context.OrganizationId); command.Parameters.AddWithValue("branch",context.BranchId);
    var rows=new List<object>(); await using var reader=await command.ExecuteReaderAsync(ct);
    while(await reader.ReadAsync(ct)) rows.Add(new { id=reader.GetGuid(0), name=reader.GetString(1), sortOrder=reader.GetInt32(2), isActive=reader.GetBoolean(3) });
    return Results.Ok(rows);
});

app.MapPost("/api/dining/areas", async (HttpRequest request, AreaInput input, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null) return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    if(string.IsNullOrWhiteSpace(input.Name)) return Results.BadRequest(new {message="اسم المنطقة مطلوب"});
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("INSERT INTO public.dining_areas(organization_id,branch_id,name,sort_order,is_active) VALUES(@org,@branch,@name,@sort,true) RETURNING id",connection);
    command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("sort",input.SortOrder);
    return Results.Ok(new { id=await command.ExecuteScalarAsync(ct), name=input.Name.Trim() });
});

app.MapPut("/api/dining/areas/{id:guid}", async (Guid id, AreaInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null) return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("UPDATE public.dining_areas SET name=@name,sort_order=@sort,is_active=@active WHERE id=@id AND organization_id=@org AND branch_id=@branch",connection);
    command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("sort",input.SortOrder);command.Parameters.AddWithValue("active",input.IsActive);
    return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});

app.MapPost("/api/dining/tables", async (TableInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null) return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    if(string.IsNullOrWhiteSpace(input.TableNumber)||input.Capacity<1) return Results.BadRequest(new {message="رقم الطاولة والسعة مطلوبان"});
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("INSERT INTO public.dining_tables(area_id,table_number,capacity,status,is_active) SELECT a.id,@number,@capacity,'available',true FROM public.dining_areas a WHERE a.id=@area AND a.organization_id=@org AND a.branch_id=@branch AND a.is_active RETURNING id",connection);
    command.Parameters.AddWithValue("area",input.AreaId);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);command.Parameters.AddWithValue("number",input.TableNumber.Trim());command.Parameters.AddWithValue("capacity",input.Capacity);
    var result=await command.ExecuteScalarAsync(ct); return result is null?Results.NotFound():Results.Ok(new {id=result});
});

app.MapPut("/api/dining/tables/{id:guid}", async (Guid id, TableInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"pos.access",ct);
    if(context is null) return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("UPDATE public.dining_tables t SET area_id=@area,table_number=@number,capacity=@capacity,is_active=@active WHERE t.id=@id AND EXISTS(SELECT 1 FROM public.dining_areas a WHERE a.id=@area AND a.organization_id=@org AND a.branch_id=@branch)",connection);
    command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("area",input.AreaId);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);command.Parameters.AddWithValue("number",input.TableNumber.Trim());command.Parameters.AddWithValue("capacity",input.Capacity);command.Parameters.AddWithValue("active",input.IsActive);
    return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});

app.MapGet("/api/inventory/items", async (
    HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "inventory.manage", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT p.name, p.sku, COALESCE(w.name, 'بدون مخزن'), COALESCE(u.abbreviation, ''),
               COALESCE(SUM(sm.quantity_in-sm.quantity_out),0), p.cost_price
        FROM public.products p
        LEFT JOIN public.units u ON u.id=p.base_unit_id AND u.organization_id=p.organization_id
        LEFT JOIN public.stock_movements sm ON sm.product_id=p.id AND sm.organization_id=p.organization_id AND sm.branch_id=@branch
        LEFT JOIN public.warehouses w ON w.id=sm.warehouse_id AND w.organization_id=p.organization_id
        WHERE p.organization_id=@org AND p.track_stock=TRUE
        GROUP BY p.id,p.name,p.sku,u.abbreviation,p.cost_price,w.name
        ORDER BY p.name,w.name
        """,connection);
    command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);
    var rows=new List<object>();
    await using var reader=await command.ExecuteReaderAsync(ct);
    while(await reader.ReadAsync(ct)) rows.Add(new {name=reader.GetString(0),sku=reader.IsDBNull(1)?null:reader.GetString(1),warehouse=reader.GetString(2),unit=reader.GetString(3),balance=reader.GetDecimal(4),cost=reader.GetDecimal(5)});
    return Results.Ok(rows);
});

app.MapGet("/api/inventory/lookups", async (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "inventory.manage", ct);
    if (context is null) return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();
    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT 'product' AS kind, p.id, p.name FROM public.products p
        WHERE p.organization_id=@org AND p.track_stock=true
        UNION ALL
        SELECT 'warehouse', w.id, w.name FROM public.warehouses w
        WHERE w.organization_id=@org AND (w.branch_id=@branch OR w.branch_id IS NULL) AND w.is_active=true
        ORDER BY kind,name
        """,connection);
    command.Parameters.AddWithValue("org",context.OrganizationId); command.Parameters.AddWithValue("branch",context.BranchId);
    var products=new List<object>(); var warehouses=new List<object>();
    await using var reader=await command.ExecuteReaderAsync(ct);
    while(await reader.ReadAsync(ct)){var item=new {id=reader.GetGuid(1),name=reader.GetString(2)};if(reader.GetString(0)=="product")products.Add(item);else warehouses.Add(item);}
    return Results.Ok(new {products,warehouses});
});

app.MapPost("/api/inventory/movement", async (MovementInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);
    if(context is null) return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    if(input.Quantity<=0 || input.UnitCost<0 || string.IsNullOrWhiteSpace(input.MovementType) || input.MovementType.Length>40)
        return Results.BadRequest(new {message="الكمية والتكلفة ونوع الحركة غير صحيحة."});
    if(input.MovementType is not ("receipt" or "issue" or "adjustment"))
        return Results.BadRequest(new {message="نوع الحركة غير مدعوم."});
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var transaction=await connection.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
    await using(var lockCmd=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext(@key))",connection,transaction))
    {lockCmd.Parameters.AddWithValue("key",input.ProductId.ToString()+input.WarehouseId.ToString());await lockCmd.ExecuteScalarAsync(ct);}
    await using(var verify=new NpgsqlCommand("""
      SELECT 1 FROM public.products p JOIN public.warehouses w ON w.organization_id=p.organization_id
      WHERE p.id=@product AND p.organization_id=@org AND p.track_stock=true AND w.id=@warehouse
        AND w.organization_id=@org AND (w.branch_id=@branch OR w.branch_id IS NULL)
      """,connection,transaction))
    {verify.Parameters.AddWithValue("product",input.ProductId);verify.Parameters.AddWithValue("warehouse",input.WarehouseId);verify.Parameters.AddWithValue("org",context.OrganizationId);verify.Parameters.AddWithValue("branch",context.BranchId);
     var exists=await verify.ExecuteScalarAsync(ct);if(exists is null){await transaction.RollbackAsync(ct);return Results.NotFound(new {message="الصنف أو المخزن غير موجود."});}}
    decimal balance;
    await using(var balanceCmd=new NpgsqlCommand("SELECT COALESCE(SUM(quantity_in-quantity_out),0) FROM public.stock_movements WHERE organization_id=@org AND branch_id=@branch AND warehouse_id=@warehouse AND product_id=@product",connection,transaction))
    {balanceCmd.Parameters.AddWithValue("org",context.OrganizationId);balanceCmd.Parameters.AddWithValue("branch",context.BranchId);balanceCmd.Parameters.AddWithValue("warehouse",input.WarehouseId);balanceCmd.Parameters.AddWithValue("product",input.ProductId);balance=(decimal)(await balanceCmd.ExecuteScalarAsync(ct)??0m);}
    if(input.MovementType=="issue" && input.Quantity>balance){await transaction.RollbackAsync(ct);return Results.BadRequest(new {message="الرصيد الحالي غير كافٍ للصرف."});}
    await using var insert=new NpgsqlCommand("""
      INSERT INTO public.stock_movements(organization_id,branch_id,warehouse_id,product_id,movement_type,quantity_in,quantity_out,unit_cost,reference_type,notes)
      VALUES(@org,@branch,@warehouse,@product,@type,@in,@out,@cost,'manual',@notes)
      """,connection,transaction);
    insert.Parameters.AddWithValue("org",context.OrganizationId);insert.Parameters.AddWithValue("branch",context.BranchId);insert.Parameters.AddWithValue("warehouse",input.WarehouseId);insert.Parameters.AddWithValue("product",input.ProductId);insert.Parameters.AddWithValue("type",input.MovementType);insert.Parameters.AddWithValue("in",input.MovementType is "receipt" or "adjustment"?input.Quantity:0m);insert.Parameters.AddWithValue("out",input.MovementType=="issue"?input.Quantity:0m);insert.Parameters.AddWithValue("cost",input.UnitCost);insert.Parameters.AddWithValue("notes",(object?)input.Notes??DBNull.Value);
    await insert.ExecuteNonQueryAsync(ct);await transaction.CommitAsync(ct);
    return Results.Ok(new {message="تم تسجيل حركة المخزون."});
});

app.MapGet("/api/inventory/movements", async (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
    var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);
    if(context is null) return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
    await using var connection=await dataSource.OpenConnectionAsync(ct);
    await using var command=new NpgsqlCommand("""
      SELECT sm.created_at,p.name,w.name,sm.movement_type,sm.quantity_in,sm.quantity_out,sm.unit_cost,sm.notes
      FROM public.stock_movements sm JOIN public.products p ON p.id=sm.product_id AND p.organization_id=sm.organization_id
      JOIN public.warehouses w ON w.id=sm.warehouse_id AND w.organization_id=sm.organization_id
      WHERE sm.organization_id=@org AND sm.branch_id=@branch
      ORDER BY sm.created_at DESC LIMIT 500
      """,connection);
    command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("branch",context.BranchId);
    var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);
    while(await reader.ReadAsync(ct)) rows.Add(new {createdAt=reader.GetFieldValue<DateTimeOffset>(0),product=reader.GetString(1),warehouse=reader.GetString(2),type=reader.GetString(3),quantityIn=reader.GetDecimal(4),quantityOut=reader.GetDecimal(5),cost=reader.GetDecimal(6),notes=reader.IsDBNull(7)?null:reader.GetString(7)});
    return Results.Ok(rows);
});

app.MapPost("/api/inventory/products", async (ProductInput input, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource dataSource, CancellationToken ct) =>
{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);
 if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name)||input.Name.Trim().Length>200||input.Cost<0||input.SalePrice<0||input.TaxRate<0||input.TaxRate>100)return Results.BadRequest(new{message="بيانات الصنف غير صحيحة."});
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("""
 INSERT INTO public.products(organization_id,name,sku,item_category_id,base_unit_id,product_type,cost_price,sale_price,tax_rate,track_stock,is_available)
 VALUES(@org,@name,@sku,@category,@unit,@type,@cost,@sale,@tax,@track,true) RETURNING id
 """,connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("sku",(object?)input.Sku?.Trim()??DBNull.Value);command.Parameters.AddWithValue("category",(object?)input.CategoryId??DBNull.Value);command.Parameters.AddWithValue("type",input.ProductType is "ingredient" or "semi_finished" ?input.ProductType:"sellable");command.Parameters.AddWithValue("cost",input.Cost);command.Parameters.AddWithValue("sale",input.SalePrice);command.Parameters.AddWithValue("tax",input.TaxRate);command.Parameters.AddWithValue("track",input.TrackStock);
 return Results.Ok(new{id=await command.ExecuteScalarAsync(ct)});
});
app.MapGet("/api/inventory/units", async (HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("SELECT id,name,abbreviation,unit_type,decimal_places FROM public.units WHERE organization_id=@org AND is_active=true ORDER BY unit_type,name",connection);command.Parameters.AddWithValue("org",context.OrganizationId);var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1),abbreviation=reader.GetString(2),unitType=reader.GetString(3),decimalPlaces=reader.GetInt16(4)});return Results.Ok(rows);
});
app.MapPost("/api/inventory/units",async(UnitInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.Name)||string.IsNullOrWhiteSpace(input.Abbreviation)||input.Name.Trim().Length>100||input.Abbreviation.Trim().Length>20||input.DecimalPlaces<0||input.DecimalPlaces>6||input.UnitType is not ("weight" or "volume" or "count" or "length"))return Results.BadRequest(new{message="بيانات الوحدة غير صحيحة."});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("INSERT INTO public.units(organization_id,name,abbreviation,unit_type,decimal_places,is_active) VALUES(@org,@name,@abbr,@type,@dp,true) RETURNING id",connection);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",input.Name.Trim());command.Parameters.AddWithValue("abbr",input.Abbreviation.Trim());command.Parameters.AddWithValue("type",input.UnitType);command.Parameters.AddWithValue("dp",input.DecimalPlaces);return Results.Ok(new{id=await command.ExecuteScalarAsync(ct)});
});
app.MapGet("/api/inventory/categories",async(HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("SELECT id,name FROM public.item_categories WHERE organization_id=@org AND is_active=true ORDER BY name",connection);command.Parameters.AddWithValue("org",context.OrganizationId);var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),name=reader.GetString(1)});return Results.Ok(rows);
});
app.MapGet("/api/suppliers", async (HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 await using var connection=await dataSource.OpenConnectionAsync(ct);
 await using var command=new NpgsqlCommand("SELECT id,company_name,contact_name,phone,phone2,email,address,tax_number,supplier_type,notes,opening_balance,is_active,created_at FROM public.suppliers WHERE organization_id=@org ORDER BY company_name",connection);command.Parameters.AddWithValue("org",context.OrganizationId);
 var rows=new List<object>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))rows.Add(new{id=reader.GetGuid(0),companyName=reader.GetString(1),contactName=reader.IsDBNull(2)?null:reader.GetString(2),phone=reader.IsDBNull(3)?null:reader.GetString(3),phone2=reader.IsDBNull(4)?null:reader.GetString(4),email=reader.IsDBNull(5)?null:reader.GetString(5),address=reader.IsDBNull(6)?null:reader.GetString(6),taxNumber=reader.IsDBNull(7)?null:reader.GetString(7),supplierType=reader.IsDBNull(8)?null:reader.GetString(8),notes=reader.IsDBNull(9)?null:reader.GetString(9),openingBalance=reader.GetDecimal(10),isActive=reader.GetBoolean(11),createdAt=reader.GetFieldValue<DateTimeOffset>(12)});return Results.Ok(rows);
});
app.MapPost("/api/suppliers",async(SupplierInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 var supplierName=string.IsNullOrWhiteSpace(input.CompanyName)?(string.IsNullOrWhiteSpace(input.Phone)? "مورد جديد":input.Phone.Trim()):input.CompanyName.Trim();if(supplierName.Length>200)return Results.BadRequest(new{message="اسم المورد طويل جدًا."});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("INSERT INTO public.suppliers(organization_id,name,company_name,contact_name,phone,phone2,email,address,tax_number,supplier_type,notes,opening_balance,is_active) VALUES(@org,@name,@company,@contact,@phone,@phone2,@email,@address,@tax,@type,@notes,@balance,@active) RETURNING id",connection);
 command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("name",supplierName);command.Parameters.AddWithValue("company",supplierName);command.Parameters.AddWithValue("contact",(object?)input.ContactName?.Trim()??DBNull.Value);command.Parameters.AddWithValue("phone",(object?)input.Phone?.Trim()??DBNull.Value);command.Parameters.AddWithValue("phone2",(object?)input.Phone2?.Trim()??DBNull.Value);command.Parameters.AddWithValue("email",(object?)input.Email?.Trim()??DBNull.Value);command.Parameters.AddWithValue("address",(object?)input.Address?.Trim()??DBNull.Value);command.Parameters.AddWithValue("tax",(object?)input.TaxNumber?.Trim()??DBNull.Value);command.Parameters.AddWithValue("type",(object?)input.SupplierType?.Trim()??DBNull.Value);command.Parameters.AddWithValue("notes",(object?)input.Notes?.Trim()??DBNull.Value);command.Parameters.AddWithValue("balance",input.OpeningBalance);command.Parameters.AddWithValue("active",input.IsActive);return Results.Ok(new{id=await command.ExecuteScalarAsync(ct)});
});
app.MapPut("/api/suppliers/{id:guid}",async(Guid id,SupplierInput input,HttpRequest request,IHttpClientFactory clients,NpgsqlDataSource dataSource,CancellationToken ct)=>{
 var context=await ResolveUserContextAsync(request,clients,dataSource,supabaseAnonKey,"inventory.manage",ct);if(context is null)return HasBearerToken(request)?Results.Forbid():Results.Unauthorized();
 if(string.IsNullOrWhiteSpace(input.CompanyName))return Results.BadRequest(new{message="اسم الشركة/المورد مطلوب."});
 await using var connection=await dataSource.OpenConnectionAsync(ct);await using var command=new NpgsqlCommand("UPDATE public.suppliers SET company_name=@company,contact_name=@contact,phone=@phone,phone2=@phone2,email=@email,address=@address,tax_number=@tax,supplier_type=@type,notes=@notes,opening_balance=@balance,is_active=@active,updated_at=now() WHERE id=@id AND organization_id=@org",connection);
 command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("org",context.OrganizationId);command.Parameters.AddWithValue("company",input.CompanyName.Trim());command.Parameters.AddWithValue("contact",(object?)input.ContactName?.Trim()??DBNull.Value);command.Parameters.AddWithValue("phone",(object?)input.Phone?.Trim()??DBNull.Value);command.Parameters.AddWithValue("phone2",(object?)input.Phone2?.Trim()??DBNull.Value);command.Parameters.AddWithValue("email",(object?)input.Email?.Trim()??DBNull.Value);command.Parameters.AddWithValue("address",(object?)input.Address?.Trim()??DBNull.Value);command.Parameters.AddWithValue("tax",(object?)input.TaxNumber?.Trim()??DBNull.Value);command.Parameters.AddWithValue("type",(object?)input.SupplierType?.Trim()??DBNull.Value);command.Parameters.AddWithValue("notes",(object?)input.Notes?.Trim()??DBNull.Value);command.Parameters.AddWithValue("balance",input.OpeningBalance);command.Parameters.AddWithValue("active",input.IsActive);return await command.ExecuteNonQueryAsync(ct)>0?Results.Ok():Results.NotFound();
});
app.MapGet("/api/dashboard/summary", async (
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "dashboard.view", ct);
    if (context is null)
        return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT
            COALESCE(SUM(i.total_amount) FILTER (WHERE i.status <> 'cancelled'), 0) AS sales_today,
            COUNT(*) FILTER (WHERE i.status <> 'cancelled') AS invoice_count,
            COALESCE(AVG(i.total_amount) FILTER (WHERE i.status <> 'cancelled'), 0) AS average_invoice,
            (SELECT COUNT(*)::int
             FROM public.products p
             WHERE p.organization_id = @organization_id AND p.is_available = TRUE) AS active_products
        FROM public.sales_invoices i
        WHERE i.organization_id = @organization_id
          AND i.branch_id = @branch_id
          AND i.issued_at >= ((now() AT TIME ZONE 'Africa/Cairo')::date::timestamp AT TIME ZONE 'Africa/Cairo')
          AND i.issued_at < (((now() AT TIME ZONE 'Africa/Cairo')::date + 1)::timestamp AT TIME ZONE 'Africa/Cairo')
        """, connection);
    command.Parameters.AddWithValue("organization_id", context.OrganizationId);
    command.Parameters.AddWithValue("branch_id", context.BranchId);

    await using var reader = await command.ExecuteReaderAsync(ct);
    await reader.ReadAsync(ct);
    return Results.Ok(new
    {
        salesToday = reader.GetDecimal(0),
        invoiceCount = reader.GetInt64(1),
        averageInvoice = reader.GetDecimal(2),
        activeProducts = reader.GetInt32(3)
    });
});

app.MapGet("/api/kitchen/tickets", async (
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    CancellationToken ct) =>
{
    var context = await ResolveUserContextAsync(request, clients, dataSource, supabaseAnonKey, "orders.view", ct);
    if (context is null)
        return HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT kt.id, kt.ticket_number, o.order_number, s.name,
               kt.status, kt.sent_at, kt.notes,
               COALESCE((
                   SELECT string_agg(
                       oi.product_name_snapshot || ' × ' || oi.quantity::text,
                       '، ' ORDER BY oi.created_at)
                   FROM public.order_items oi
                   WHERE oi.order_id = kt.order_id
                     AND oi.prep_station_id = kt.prep_station_id
               ), '') AS item_summary
        FROM public.kitchen_tickets kt
        JOIN public.orders o ON o.id = kt.order_id
        JOIN public.prep_stations s
          ON s.id = kt.prep_station_id
         AND s.organization_id = o.organization_id
         AND (s.branch_id IS NULL OR s.branch_id = o.branch_id)
        WHERE o.organization_id = @organization_id
          AND o.branch_id = @branch_id
          AND kt.status NOT IN ('completed', 'cancelled')
        ORDER BY kt.sent_at
        LIMIT 200
        """, connection);
    command.Parameters.AddWithValue("organization_id", context.OrganizationId);
    command.Parameters.AddWithValue("branch_id", context.BranchId);

    var tickets = new List<object>();
    await using var reader = await command.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        tickets.Add(new
        {
            id = reader.GetGuid(0),
            ticketNumber = reader.GetInt64(1),
            orderNumber = reader.GetInt64(2),
            stationName = reader.GetString(3),
            status = reader.GetString(4),
            sentAt = reader.GetFieldValue<DateTimeOffset>(5),
            notes = reader.IsDBNull(6) ? null : reader.GetString(6),
            itemSummary = reader.GetString(7)
        });
    }

    return Results.Ok(tickets);
});

app.UseHttpsRedirection();
app.MapGet("/", () => Results.Ok(new { application = "EG SOFT", service = "API", status = "running" }));

app.MapGet("/api/health/database", async (
    NpgsqlDataSource dataSource,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    try
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        await command.ExecuteScalarAsync(ct);
        return Results.Ok(new { status = "connected" });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Supabase database health check failed.");
        return Results.Json(
            new
            {
                title = "Database connection failed",
                detail = app.Environment.IsDevelopment()
                    ? $"{ex.GetType().Name}: {ex.Message}"
                    : "The API could not query the configured database.",
                status = StatusCodes.Status503ServiceUnavailable
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.Run();

static bool HasBearerToken(HttpRequest request) =>
    AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) &&
    string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) &&
    !string.IsNullOrWhiteSpace(header.Parameter);

static async Task<UserContext?> ResolveUserContextAsync(
    HttpRequest request,
    IHttpClientFactory clients,
    NpgsqlDataSource dataSource,
    string supabaseAnonKey,
    string permissionCode,
    CancellationToken ct)
{
    if (!HasBearerToken(request) ||
        !AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization))
        return null;

    using var authRequest = new HttpRequestMessage(HttpMethod.Get, "auth/v1/user");
    authRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorization.Parameter);
    authRequest.Headers.Add("apikey", supabaseAnonKey);

    using var authResponse = await clients.CreateClient("SupabaseAuth").SendAsync(authRequest, ct);
    if (!authResponse.IsSuccessStatusCode)
        return null;

    using var authJson = await JsonDocument.ParseAsync(
        await authResponse.Content.ReadAsStreamAsync(ct),
        cancellationToken: ct);
    if (!authJson.RootElement.TryGetProperty("id", out var idElement) ||
        !Guid.TryParse(idElement.GetString(), out var authUserId))
        return null;

    Guid? requestedBranchId = null;
    if (request.Headers.TryGetValue("X-Branch-Id", out var branchHeader))
    {
        if (!Guid.TryParse(branchHeader.ToString(), out var parsedBranchId))
            return null;
        requestedBranchId = parsedBranchId;
    }

    await using var connection = await dataSource.OpenConnectionAsync(ct);
    await using var command = new NpgsqlCommand("""
        SELECT DISTINCT u.organization_id, ur.branch_id
        FROM public.app_users u
        JOIN public.user_roles ur ON ur.user_id = u.id
        JOIN public.roles r
          ON r.id = ur.role_id AND r.organization_id = u.organization_id
        JOIN public.branches b
          ON b.id = ur.branch_id
         AND b.organization_id = u.organization_id
         AND b.is_active = TRUE
        JOIN public.role_permissions rp ON rp.role_id = r.id
        JOIN public.permissions p ON p.id = rp.permission_id
        WHERE u.id = @user_id
          AND u.is_active = TRUE
          AND p.code = @permission_code
          AND (CAST(@branch_id AS uuid) IS NULL OR ur.branch_id = @branch_id)
        ORDER BY ur.branch_id
        LIMIT 2
        """, connection);
    command.Parameters.AddWithValue("user_id", authUserId);
    command.Parameters.AddWithValue("permission_code", permissionCode);
    command.Parameters.AddWithValue("branch_id", (object?)requestedBranchId ?? DBNull.Value);

    Guid? organizationId = null;
    Guid? branchId = null;
    var rowCount = 0;
    await using var reader = await command.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        rowCount++;
        organizationId = reader.GetGuid(0);
        branchId = reader.GetGuid(1);
    }

    // Never pick an arbitrary branch when a user belongs to multiple branches.
    if (rowCount != 1 || organizationId is null || branchId is null)
        return null;

    return new UserContext(organizationId.Value, branchId.Value);
}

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

sealed record UserContext(Guid OrganizationId, Guid BranchId);
sealed record AreaInput(string Name, int SortOrder=0, bool IsActive=true);
sealed record TableInput(Guid AreaId, string TableNumber, short Capacity=4, bool IsActive=true);
sealed record LoginRequest(string Email, string Password);
sealed record RefreshRequest(string RefreshToken);
sealed record ProductInput(string Name,string? Sku,Guid? CategoryId,string ProductType,decimal Cost,decimal SalePrice,decimal TaxRate,bool TrackStock,Guid? BaseUnitId=null);
sealed record MovementInput(Guid ProductId,Guid WarehouseId,decimal Quantity,decimal UnitCost,string MovementType,string? Notes);
sealed record UnitInput(string Name,string Abbreviation,string UnitType,short DecimalPlaces=2);
sealed record MenuCategoryInput(string Name,string? Description,int SortOrder=0,bool IsActive=true,Guid? PrepStationId=null);
sealed record PosOrderItemInput(Guid ProductId,int Quantity,string? Note=null);
sealed record PosOrderInput(string OrderType,Guid? TableId,decimal Discount,decimal DeliveryFee,string? Notes,List<PosOrderItemInput> Items);
sealed record PosCustomerInput(string? Name, string? Phone, string? Address);
sealed record PosCloseInput(bool AssumePaid, decimal ReceivedAmount, string? PaymentMethod);
sealed record PosMoveTableInput(Guid TargetTableId);
sealed record PosMergeInput(Guid TargetTableId, Guid SourceTableId);
sealed record PosRemoveItemInput(Guid ProductId, int Quantity);
sealed record PosMoveItemInput(Guid ProductId, int Quantity, Guid TargetTableId);
sealed record PosMoveItemsBatchInput(Guid TargetTableId, List<PosMoveItemRequest> Items);
sealed record PosMoveItemRequest(Guid ProductId, int Quantity);
sealed record SupplierInput(string CompanyName,string? ContactName,string? Phone,string? Phone2,string? Email,string? Address,string? TaxNumber,string? SupplierType,string? Notes,decimal OpeningBalance=0,bool IsActive=true);

sealed record MenuStationInput(string Name,string Type="custom",int SortOrder=0);
sealed record MenuProductInput(string Name,string? Sku,Guid CategoryId,decimal Cost,decimal SalePrice,decimal TaxRate,bool TrackStock=true,bool IsAvailable=true);
sealed record RecipeComponentInput(Guid IngredientProductId,decimal Quantity);
sealed record RecipeInput(string Name,Guid OutputProductId,string Type,decimal YieldQuantity,List<RecipeComponentInput> Components,string? Notes=null);
sealed record ProductionComponentInput(Guid IngredientProductId,decimal PlannedQuantity,decimal ActualQuantity,decimal UnitCost);
sealed record ProductionInput(Guid? RecipeId,Guid OutputProductId,decimal PlannedQuantity,decimal ActualQuantity,List<ProductionComponentInput> Components,string? Notes=null);
