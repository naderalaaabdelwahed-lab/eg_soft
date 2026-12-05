    // ---------------------------------------------------------------------
    // End-of-day report
    // ---------------------------------------------------------------------
    private static void MapReports(
        WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        app.MapGet("/api/pos/end-of-day", async (DateTime? date, Guid? shiftId, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            var from = (date ?? DateTime.Today).Date;
            var to = from.AddDays(1);

            var day = await AggregateAsync(connection, context, from, to, null, ct);

            Guid? activeShift = shiftId;
            DateTimeOffset? openedAt = null, closedAt = null;
            decimal? openingFloat = null, countedCash = null, expectedCash = null, difference = null;
            string? shiftStatus = null;

            if (await TableExistsAsync(connection, "cash_shifts", ct))
            {
                await using var shiftCmd = new NpgsqlCommand("""
                    SELECT id, opened_at, closed_at, opening_float, counted_cash, expected_cash, difference, status
                    FROM public.cash_shifts
                    WHERE organization_id=@org AND branch_id=@branch
                      AND (@shift IS NULL OR id=@shift)
                      AND (@shift IS NOT NULL OR status='open')
                    ORDER BY opened_at DESC LIMIT 1
                    """, connection);
                shiftCmd.Parameters.AddWithValue("org", context.OrganizationId);
                shiftCmd.Parameters.AddWithValue("branch", context.BranchId);
                shiftCmd.Parameters.AddWithValue("shift", (object?)shiftId ?? DBNull.Value);
                await using var reader = await shiftCmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    activeShift = reader.GetGuid(0);
                    openedAt = reader.GetFieldValue<DateTimeOffset>(1);
                    closedAt = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2);
                    openingFloat = reader.GetDecimal(3);
                    countedCash = reader.IsDBNull(4) ? null : reader.GetDecimal(4);
                    expectedCash = reader.IsDBNull(5) ? null : reader.GetDecimal(5);
                    difference = reader.IsDBNull(6) ? null : reader.GetDecimal(6);
                    shiftStatus = reader.GetString(7);
                }
            }

            DayAggregate? shift = null;
            if (activeShift is not null)
                shift = await AggregateAsync(connection, context, from, to, activeShift, ct);

            return Results.Ok(new
            {
                date = from.ToString("yyyy-MM-dd"),
                day,
                shift = shift is null ? null : new
                {
                    id = activeShift,
                    openedAt,
                    closedAt,
                    openingFloat,
                    countedCash,
                    expectedCash,
                    difference,
                    status = shiftStatus,
                    orders = shift.Orders,
                    subtotal = shift.Subtotal,
                    discounts = shift.Discounts,
                    tax = shift.Tax,
                    gross = shift.Gross,
                    returns = shift.Returns,
                    returnsTotal = shift.ReturnsTotal,
                    returnsTax = shift.ReturnsTax,
                    net = shift.Gross - shift.ReturnsTotal,
                    methods = shift.Methods
                }
            });
        });
    }

    private static async Task<DayAggregate> AggregateAsync(
        NpgsqlConnection connection,
        UserContext context,
        DateTime from,
        DateTime to,
        Guid? shiftId,
        CancellationToken ct)
    {
        var shiftFilter = shiftId is null ? string.Empty : " AND shift_id=@shift";
        int orders = 0;
        decimal subtotal = 0, discounts = 0, tax = 0, gross = 0;

        await using (var command = new NpgsqlCommand($"""
            SELECT COUNT(*)::int, COALESCE(SUM(subtotal),0), COALESCE(SUM(discount_amount),0),
                   COALESCE(SUM(tax_amount),0), COALESCE(SUM(total_amount),0)
            FROM public.orders
            WHERE organization_id=@org AND branch_id=@branch
              AND status IN ('completed','served')
              AND opened_at>=@from AND opened_at<@to{shiftFilter}
            """, connection))
        {
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("to", to);
            if (shiftId is not null) command.Parameters.AddWithValue("shift", shiftId.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                orders = reader.GetInt32(0);
                subtotal = reader.GetDecimal(1);
                discounts = reader.GetDecimal(2);
                tax = reader.GetDecimal(3);
                gross = reader.GetDecimal(4);
            }
        }

        var methods = new List<MethodLine>();
        var hasPayment = await ColumnExistsAsync(connection, "orders", "payment_method", ct);
        await using (var command = new NpgsqlCommand($"""
            SELECT {(hasPayment ? "COALESCE(payment_method,'unknown')" : "'unknown'::text")} AS method,
                   COUNT(*)::int, COALESCE(SUM(total_amount),0)
            FROM public.orders
            WHERE organization_id=@org AND branch_id=@branch
              AND status IN ('completed','served')
              AND opened_at>=@from AND opened_at<@to{shiftFilter}
            GROUP BY 1 ORDER BY 3 DESC
            """, connection))
        {
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("to", to);
            if (shiftId is not null) command.Parameters.AddWithValue("shift", shiftId.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                methods.Add(new MethodLine(reader.GetString(0), reader.GetInt32(1), reader.GetDecimal(2)));
        }

        int returns = 0;
        decimal returnsTotal = 0, returnsTax = 0;
        if (await TableExistsAsync(connection, "sales_returns", ct))
        {
            await using var command = new NpgsqlCommand($"""
                SELECT COUNT(*)::int, COALESCE(SUM(total_amount),0), COALESCE(SUM(tax_amount),0)
                FROM public.sales_returns
                WHERE organization_id=@org AND branch_id=@branch
                  AND created_at>=@from AND created_at<@to{shiftFilter}
                """, connection);
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("to", to);
            if (shiftId is not null) command.Parameters.AddWithValue("shift", shiftId.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                returns = reader.GetInt32(0);
                returnsTotal = reader.GetDecimal(1);
                returnsTax = reader.GetDecimal(2);
            }
        }

        return new DayAggregate(orders, subtotal, discounts, tax, gross, returns, returnsTotal, returnsTax, methods);
    }

    // ---------------------------------------------------------------------
    // Branch settings: shop details on the receipt and the tax rate
    // ---------------------------------------------------------------------
    private static void MapSettingsWrite(
        WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        app.MapPut("/api/pos/settings", async (BranchSettingsInput input, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);
            if (input.TaxRate < 0 || input.TaxRate > 100)
                return Results.BadRequest(new { message = "نسبة الضريبة يجب أن تكون بين 0 و100." });

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            var sets = new List<string>();
            await using var command = new NpgsqlCommand();
            command.Connection = connection;

            if (await ColumnExistsAsync(connection, "branches", "tax_rate", ct))
            {
                sets.Add("tax_rate=@tax");
                command.Parameters.AddWithValue("tax", input.TaxRate);
            }
            foreach (var (column, value) in new (string Column, string? Value)[]
                     {
                         ("shop_name", input.ShopName),
                         ("shop_address", input.ShopAddress),
                         ("shop_phone", input.ShopPhone),
                         ("shop_tax_number", input.ShopTaxNumber)
                     })
            {
                if (await ColumnExistsAsync(connection, "branches", column, ct))
                {
                    sets.Add($"{column}=@{column}");
                    command.Parameters.AddWithValue(column, (object?)value?.Trim() ?? DBNull.Value);
                }
            }

            if (sets.Count == 0)
                return Results.Json(new { message = "أعمدة إعدادات الفرع غير موجودة. شغّل ملف الترحيل في Supabase أولًا." }, statusCode: 503);

            command.CommandText = $"UPDATE public.branches SET {string.Join(", ", sets)} WHERE id=@branch AND organization_id=@org";
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("org", context.OrganizationId);
            await command.ExecuteNonQueryAsync(ct);

            return Results.Ok(new { saved = true });
        });
    }

