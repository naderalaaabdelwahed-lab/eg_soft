using System.Net.Http.Headers;
using Npgsql;

namespace EGPOS.API;

/// <summary>
/// Shifts/cash drawer, sales returns, payment method, branch tax rate and the
/// settings the receipt needs. Every table and column used here is created by
/// database/migrations/20261205_shifts_returns_payments.sql; the handlers check
/// for it first so an API running against a database without the migration keeps
/// working instead of failing.
/// </summary>
internal static class PosOperationsEndpoints
{
    public static void MapPosOperations(
        this WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        MapShifts(app, dataSource, resolveUser);
        MapReturns(app, dataSource, resolveUser);
        MapSettings(app, dataSource, resolveUser);
        MapReports(app, dataSource, resolveUser);
        MapSettingsWrite(app, dataSource, resolveUser);
    }

    // ---------------------------------------------------------------------
    // Shifts / cash drawer
    // ---------------------------------------------------------------------
    private static void MapShifts(
        WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        app.MapGet("/api/pos/shifts/current", async (HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "cash_shifts", ct))
                return Results.Ok(new { ready = false, shift = (ShiftSummary?)null, message = "جدول الورديات غير موجود. شغّل ملف الترحيل 20261205_shifts_returns_payments.sql في Supabase." });

            var shift = await LoadOpenShiftAsync(connection, context, ct);
            return Results.Ok(new { ready = true, shift });
        });

        app.MapGet("/api/pos/shifts", async (HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "cash_shifts", ct))
                return Results.Ok(new { ready = false, shifts = Array.Empty<ShiftSummary>() });

            var list = new List<ShiftSummary>();
            await using var command = new NpgsqlCommand("""
                SELECT id, opened_at, opening_float, COALESCE(opened_by_name,''), closed_at, counted_cash, expected_cash, difference, status
                FROM public.cash_shifts
                WHERE organization_id=@org AND branch_id=@branch
                ORDER BY opened_at DESC LIMIT 30
                """, connection);
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);

            var rows = new List<(Guid Id, DateTimeOffset OpenedAt, decimal OpeningFloat, string OpenedBy, DateTimeOffset? ClosedAt, decimal? Counted, decimal? Expected, decimal? Difference, string Status)>();
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    rows.Add((
                        reader.GetGuid(0),
                        reader.GetFieldValue<DateTimeOffset>(1),
                        reader.GetDecimal(2),
                        reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                        reader.IsDBNull(5) ? null : reader.GetDecimal(5),
                        reader.IsDBNull(6) ? null : reader.GetDecimal(6),
                        reader.IsDBNull(7) ? null : reader.GetDecimal(7),
                        reader.GetString(8)));
            }

            foreach (var row in rows)
            {
                var totals = await ShiftTotalsAsync(connection, context, row.Id, ct);
                var expected = row.Status == "open"
                    ? row.OpeningFloat + totals.CashSales - totals.CashRefunds
                    : row.Expected ?? (row.OpeningFloat + totals.CashSales - totals.CashRefunds);
                list.Add(new ShiftSummary(
                    row.Id, row.OpenedAt, row.OpeningFloat, row.OpenedBy, row.ClosedAt,
                    row.Counted, expected, row.Difference ?? (row.Counted is null ? null : row.Counted - expected),
                    row.Status, totals.Orders, totals.TotalSales, totals.CashSales, totals.OtherSales,
                    totals.Refunds, totals.CashRefunds));
            }

            return Results.Ok(new { ready = true, shifts = list });
        });

        app.MapPost("/api/pos/shifts/open", async (ShiftOpenInput input, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);
            if (input.OpeningFloat < 0) return Results.BadRequest(new { message = "الرصيد الافتتاحي لا يكون سالبًا." });
            if (input.OpeningFloat > 10_000_000) return Results.BadRequest(new { message = "الرصيد الافتتاحي غير منطقي." });

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "cash_shifts", ct))
                return Results.Json(new { message = "جدول الورديات غير موجود. شغّل ملف الترحيل في Supabase أولًا." }, statusCode: 503);

            try
            {
                await using var command = new NpgsqlCommand("""
                    INSERT INTO public.cash_shifts(organization_id, branch_id, opened_by_name, opening_float, notes)
                    VALUES(@org, @branch, @opened_by, @float, @notes)
                    RETURNING id
                    """, connection);
                command.Parameters.AddWithValue("org", context.OrganizationId);
                command.Parameters.AddWithValue("branch", context.BranchId);
                command.Parameters.AddWithValue("opened_by", (object?)input.OpenedByName?.Trim() ?? DBNull.Value);
                command.Parameters.AddWithValue("float", input.OpeningFloat);
                command.Parameters.AddWithValue("notes", (object?)input.Notes?.Trim() ?? DBNull.Value);
                await command.ExecuteScalarAsync(ct);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Results.Conflict(new { message = "توجد وردية مفتوحة بالفعل لهذا الفرع. أغلقها قبل فتح وردية جديدة." });
            }

            var shift = await LoadOpenShiftAsync(connection, context, ct);
            return Results.Ok(new { ready = true, shift });
        });

        app.MapPost("/api/pos/shifts/close", async (ShiftCloseInput input, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);
            if (input.CountedCash < 0) return Results.BadRequest(new { message = "النقدية المعدودة لا تكون سالبة." });

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "cash_shifts", ct))
                return Results.Json(new { message = "جدول الورديات غير موجود. شغّل ملف الترحيل في Supabase أولًا." }, statusCode: 503);

            Guid shiftId;
            decimal openingFloat;
            await using (var find = new NpgsqlCommand("""
                SELECT id, opening_float FROM public.cash_shifts
                WHERE organization_id=@org AND branch_id=@branch AND status='open'
                ORDER BY opened_at DESC LIMIT 1 FOR UPDATE
                """, connection))
            {
                find.Parameters.AddWithValue("org", context.OrganizationId);
                find.Parameters.AddWithValue("branch", context.BranchId);
                await using var reader = await find.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Results.BadRequest(new { message = "لا توجد وردية مفتوحة لإغلاقها." });
                shiftId = reader.GetGuid(0);
                openingFloat = reader.GetDecimal(1);
            }

            var totals = await ShiftTotalsAsync(connection, context, shiftId, ct);
            var expected = openingFloat + totals.CashSales - totals.CashRefunds;
            var difference = input.CountedCash - expected;

            await using (var update = new NpgsqlCommand("""
                UPDATE public.cash_shifts
                SET status='closed', closed_at=now(), closed_by_name=@closed_by,
                    counted_cash=@counted, expected_cash=@expected, difference=@difference,
                    notes=COALESCE(@notes, notes)
                WHERE id=@id
                """, connection))
            {
                update.Parameters.AddWithValue("id", shiftId);
                update.Parameters.AddWithValue("closed_by", (object?)input.ClosedByName?.Trim() ?? DBNull.Value);
                update.Parameters.AddWithValue("counted", input.CountedCash);
                update.Parameters.AddWithValue("expected", expected);
                update.Parameters.AddWithValue("difference", difference);
                update.Parameters.AddWithValue("notes", (object?)input.Notes?.Trim() ?? DBNull.Value);
                await update.ExecuteNonQueryAsync(ct);
            }

            return Results.Ok(new
            {
                shiftId,
                openingFloat,
                expectedCash = expected,
                countedCash = input.CountedCash,
                difference,
                orders = totals.Orders,
                totalSales = totals.TotalSales,
                cashSales = totals.CashSales,
                otherSales = totals.OtherSales,
                refunds = totals.Refunds,
                cashRefunds = totals.CashRefunds
            });
        });
    }

    // ---------------------------------------------------------------------
    // Returns / refunds
    // ---------------------------------------------------------------------
    private static void MapReturns(
        WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        app.MapGet("/api/pos/orders/{id:guid}/returnable", async (Guid id, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "sales_returns", ct))
                return Results.Json(new { message = "جداول المرتجعات غير موجودة. شغّل ملف الترحيل في Supabase أولًا." }, statusCode: 503);

            Guid orderId;
            long orderNumber;
            DateTimeOffset openedAt;
            decimal subtotal, discount, tax, total, returned;
            string status;
            string? paymentMethod;
            await using (var orderCmd = new NpgsqlCommand("""
                SELECT id, order_number, opened_at, subtotal, discount_amount, tax_amount, total_amount,
                       COALESCE(returned_amount,0), status, payment_method
                FROM public.orders
                WHERE id=@id AND organization_id=@org AND branch_id=@branch
                """, connection))
            {
                orderCmd.Parameters.AddWithValue("id", id);
                orderCmd.Parameters.AddWithValue("org", context.OrganizationId);
                orderCmd.Parameters.AddWithValue("branch", context.BranchId);
                await using var reader = await orderCmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Results.NotFound(new { message = "الطلب غير موجود في هذا الفرع." });
                orderId = reader.GetGuid(0);
                orderNumber = reader.GetInt64(1);
                openedAt = reader.GetFieldValue<DateTimeOffset>(2);
                subtotal = reader.GetDecimal(3);
                discount = reader.GetDecimal(4);
                tax = reader.GetDecimal(5);
                total = reader.GetDecimal(6);
                returned = reader.GetDecimal(7);
                status = reader.GetString(8);
                paymentMethod = reader.IsDBNull(9) ? null : reader.GetString(9);
            }

            var items = new List<object>();
            await using (var itemsCmd = new NpgsqlCommand("""
                SELECT oi.id, oi.product_id, oi.product_name_snapshot, oi.quantity, oi.unit_price,
                       COALESCE((SELECT SUM(ri.quantity) FROM public.sales_return_items ri
                                 WHERE ri.order_item_id = oi.id), 0)
                FROM public.order_items oi
                WHERE oi.order_id=@order
                ORDER BY oi.product_name_snapshot
                """, connection))
            {
                itemsCmd.Parameters.AddWithValue("order", orderId);
                await using var reader = await itemsCmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var quantity = reader.GetDecimal(3);
                    var returnedQty = reader.GetDecimal(5);
                    items.Add(new
                    {
                        id = reader.GetGuid(0),
                        productId = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1),
                        name = reader.GetString(2),
                        quantity,
                        unitPrice = reader.GetDecimal(4),
                        returnedQuantity = returnedQty,
                        remaining = Math.Max(0, quantity - returnedQty)
                    });
                }
            }

            return Results.Ok(new
            {
                id = orderId,
                number = orderNumber,
                openedAt,
                status,
                subtotal,
                discount,
                tax,
                total,
                returnedAmount = returned,
                paymentMethod,
                items
            });
        });

        app.MapPost("/api/pos/returns", async (ReturnInput input, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);
            if (input.Items is null || input.Items.Count == 0)
                return Results.BadRequest(new { message = "اختَر صنفًا واحدًا على الأقل للإرجاع." });
            if (input.Items.Any(i => i.Quantity <= 0))
                return Results.BadRequest(new { message = "الكمية المرتجعة يجب أن تكون أكبر من صفر." });
            var refundMethod = string.IsNullOrWhiteSpace(input.RefundMethod) ? "cash" : input.RefundMethod.Trim().ToLowerInvariant();
            if (refundMethod is not ("cash" or "card" or "wallet" or "none"))
                return Results.BadRequest(new { message = "طريقة رد المبلغ غير مدعومة." });

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "sales_returns", ct))
                return Results.Json(new { message = "جداول المرتجعات غير موجودة. شغّل ملف الترحيل في Supabase أولًا." }, statusCode: 503);

            await using var transaction = await connection.BeginTransactionAsync(ct);

            decimal orderSubtotal, orderDiscount, orderTax, orderTotal;
            string orderStatus;
            Guid? shiftId;
            await using (var orderCmd = new NpgsqlCommand("""
                SELECT subtotal, discount_amount, tax_amount, total_amount, status,
                       COALESCE(shift_id, (SELECT s.id FROM public.cash_shifts s
                                           WHERE s.organization_id=@org AND s.branch_id=@branch AND s.status='open'
                                           ORDER BY s.opened_at DESC LIMIT 1))
                FROM public.orders
                WHERE id=@id AND organization_id=@org AND branch_id=@branch
                FOR UPDATE
                """, connection, transaction))
            {
                orderCmd.Parameters.AddWithValue("id", input.OrderId);
                orderCmd.Parameters.AddWithValue("org", context.OrganizationId);
                orderCmd.Parameters.AddWithValue("branch", context.BranchId);
                await using var reader = await orderCmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                {
                    await transaction.RollbackAsync(ct);
                    return Results.NotFound(new { message = "الطلب غير موجود في هذا الفرع." });
                }
                orderSubtotal = reader.GetDecimal(0);
                orderDiscount = reader.GetDecimal(1);
                orderTax = reader.GetDecimal(2);
                orderTotal = reader.GetDecimal(3);
                orderStatus = reader.GetString(4);
                shiftId = reader.IsDBNull(5) ? null : reader.GetGuid(5);
            }

            if (orderStatus is not ("completed" or "served"))
            {
                await transaction.RollbackAsync(ct);
                return Results.BadRequest(new { message = "لا يمكن إرجاع طلب غير مكتمل أو مدفوع." });
            }

            var picked = new List<(Guid OrderItemId, Guid? ProductId, string Name, decimal Quantity, decimal UnitPrice)>();
            foreach (var line in input.Items)
            {
                await using var itemCmd = new NpgsqlCommand("""
                    SELECT oi.id, oi.product_id, oi.product_name_snapshot, oi.quantity, oi.unit_price,
                           COALESCE((SELECT SUM(ri.quantity) FROM public.sales_return_items ri
                                     WHERE ri.order_item_id = oi.id), 0)
                    FROM public.order_items oi
                    WHERE oi.id=@id AND oi.order_id=@order
                    FOR UPDATE
                    """, connection, transaction);
                itemCmd.Parameters.AddWithValue("id", line.OrderItemId);
                itemCmd.Parameters.AddWithValue("order", input.OrderId);
                await using var reader = await itemCmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                {
                    await transaction.RollbackAsync(ct);
                    return Results.BadRequest(new { message = "أحد الأصناف المطلوب إرجاعها غير موجود في هذا الطلب." });
                }
                var soldQty = reader.GetDecimal(3);
                var alreadyReturned = reader.GetDecimal(5);
                var remaining = soldQty - alreadyReturned;
                if (line.Quantity > remaining)
                {
                    await transaction.RollbackAsync(ct);
                    return Results.BadRequest(new { message = $"الكمية المطلوبة أكبر من المتبقي من الصنف «{reader.GetString(2)}»." });
                }
                picked.Add((reader.GetGuid(0), reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1), reader.GetString(2), line.Quantity, reader.GetDecimal(4)));
            }

            var returnSubtotal = picked.Sum(p => p.UnitPrice * p.Quantity);
            var ratio = orderSubtotal > 0 ? returnSubtotal / orderSubtotal : 0m;
            var returnDiscount = Math.Round(orderDiscount * ratio, 2, MidpointRounding.AwayFromZero);
            var returnTax = Math.Round(orderTax * ratio, 2, MidpointRounding.AwayFromZero);
            var returnTotal = Math.Round(returnSubtotal - returnDiscount + returnTax, 2, MidpointRounding.AwayFromZero);

            long returnNumber;
            await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext(@key))", connection, transaction))
            {
                lockCmd.Parameters.AddWithValue("key", "sales_return:" + context.BranchId);
                await lockCmd.ExecuteScalarAsync(ct);
            }
            await using (var numberCmd = new NpgsqlCommand("""
                SELECT COALESCE(MAX(return_number),0)+1 FROM public.sales_returns
                WHERE organization_id=@org AND branch_id=@branch
                """, connection, transaction))
            {
                numberCmd.Parameters.AddWithValue("org", context.OrganizationId);
                numberCmd.Parameters.AddWithValue("branch", context.BranchId);
                returnNumber = (long)(await numberCmd.ExecuteScalarAsync(ct) ?? 1L);
            }

            Guid returnId;
            await using (var insertReturn = new NpgsqlCommand("""
                INSERT INTO public.sales_returns(organization_id, branch_id, return_number, order_id, shift_id,
                                                 reason, refund_method, subtotal, discount_amount, tax_amount, total_amount, restock)
                VALUES(@org, @branch, @number, @order, @shift, @reason, @method, @subtotal, @discount, @tax, @total, @restock)
                RETURNING id
                """, connection, transaction))
            {
                insertReturn.Parameters.AddWithValue("org", context.OrganizationId);
                insertReturn.Parameters.AddWithValue("branch", context.BranchId);
                insertReturn.Parameters.AddWithValue("number", returnNumber);
                insertReturn.Parameters.AddWithValue("order", input.OrderId);
                insertReturn.Parameters.AddWithValue("shift", (object?)shiftId ?? DBNull.Value);
                insertReturn.Parameters.AddWithValue("reason", (object?)input.Reason?.Trim() ?? DBNull.Value);
                insertReturn.Parameters.AddWithValue("method", refundMethod);
                insertReturn.Parameters.AddWithValue("subtotal", returnSubtotal);
                insertReturn.Parameters.AddWithValue("discount", returnDiscount);
                insertReturn.Parameters.AddWithValue("tax", returnTax);
                insertReturn.Parameters.AddWithValue("total", returnTotal);
                insertReturn.Parameters.AddWithValue("restock", input.Restock);
                returnId = (Guid)(await insertReturn.ExecuteScalarAsync(ct))!;
            }

            foreach (var line in picked)
            {
                var lineTax = returnSubtotal > 0 ? Math.Round(returnTax * (line.UnitPrice * line.Quantity) / returnSubtotal, 2, MidpointRounding.AwayFromZero) : 0m;
                await using var insertItem = new NpgsqlCommand("""
                    INSERT INTO public.sales_return_items(return_id, order_item_id, product_id, product_name_snapshot,
                                                          quantity, unit_price, tax_amount, line_total)
                    VALUES(@return, @item, @product, @name, @quantity, @price, @tax, @line)
                    """, connection, transaction);
                insertItem.Parameters.AddWithValue("return", returnId);
                insertItem.Parameters.AddWithValue("item", line.OrderItemId);
                insertItem.Parameters.AddWithValue("product", (object?)line.ProductId ?? DBNull.Value);
                insertItem.Parameters.AddWithValue("name", line.Name);
                insertItem.Parameters.AddWithValue("quantity", line.Quantity);
                insertItem.Parameters.AddWithValue("price", line.UnitPrice);
                insertItem.Parameters.AddWithValue("tax", lineTax);
                insertItem.Parameters.AddWithValue("line", line.UnitPrice * line.Quantity);
                await insertItem.ExecuteNonQueryAsync(ct);
            }

            // Stock goes back in only for products that track it, through the existing movement ledger.
            var restocked = 0;
            if (input.Restock)
            {
                Guid? warehouseId = null;
                await using (var warehouseCmd = new NpgsqlCommand("""
                    SELECT id FROM public.warehouses
                    WHERE organization_id=@org AND (branch_id=@branch OR branch_id IS NULL) AND is_active
                    ORDER BY (branch_id IS NULL) LIMIT 1
                    """, connection, transaction))
                {
                    warehouseCmd.Parameters.AddWithValue("org", context.OrganizationId);
                    warehouseCmd.Parameters.AddWithValue("branch", context.BranchId);
                    var found = await warehouseCmd.ExecuteScalarAsync(ct);
                    warehouseId = found is Guid guid ? guid : null;
                }

                if (warehouseId is not null)
                {
                    foreach (var line in picked.Where(p => p.ProductId is not null))
                    {
                        await using var moveCmd = new NpgsqlCommand("""
                            INSERT INTO public.stock_movements(organization_id, branch_id, warehouse_id, product_id,
                                                               movement_type, quantity_in, quantity_out, unit_cost, reference_type, notes)
                            SELECT @org, @branch, @warehouse, p.id, 'receipt', @quantity, 0, @cost, 'sales_return', @notes
                            FROM public.products p
                            WHERE p.id=@product AND p.organization_id=@org AND p.track_stock=true
                            """, connection, transaction);
                        moveCmd.Parameters.AddWithValue("org", context.OrganizationId);
                        moveCmd.Parameters.AddWithValue("branch", context.BranchId);
                        moveCmd.Parameters.AddWithValue("warehouse", warehouseId.Value);
                        moveCmd.Parameters.AddWithValue("product", line.ProductId!.Value);
                        moveCmd.Parameters.AddWithValue("quantity", line.Quantity);
                        moveCmd.Parameters.AddWithValue("cost", line.UnitPrice);
                        moveCmd.Parameters.AddWithValue("notes", $"مرتجع فاتورة #{returnNumber}");
                        restocked += await moveCmd.ExecuteNonQueryAsync(ct);
                    }
                }
            }

            // Mark the original order; it is never deleted or rewritten.
            string returnStatus;
            await using (var remainingCmd = new NpgsqlCommand("""
                SELECT COALESCE(SUM(oi.quantity),0) - COALESCE((SELECT SUM(ri.quantity)
                         FROM public.sales_return_items ri WHERE ri.order_item_id IN (
                             SELECT oi2.id FROM public.order_items oi2 WHERE oi2.order_id=@order)), 0)
                FROM public.order_items oi WHERE oi.order_id=@order
                """, connection, transaction))
            {
                remainingCmd.Parameters.AddWithValue("order", input.OrderId);
                var remaining = Convert.ToDecimal(await remainingCmd.ExecuteScalarAsync(ct) ?? 0m);
                returnStatus = remaining <= 0 ? "full" : "partial";
            }

            await using (var updateOrder = new NpgsqlCommand("""
                UPDATE public.orders
                SET returned_amount = COALESCE(returned_amount,0) + @amount, return_status=@status
                WHERE id=@id
                """, connection, transaction))
            {
                updateOrder.Parameters.AddWithValue("id", input.OrderId);
                updateOrder.Parameters.AddWithValue("amount", returnTotal);
                updateOrder.Parameters.AddWithValue("status", returnStatus);
                await updateOrder.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);

            return Results.Ok(new
            {
                id = returnId,
                returnNumber,
                orderId = input.OrderId,
                subtotal = returnSubtotal,
                discount = returnDiscount,
                tax = returnTax,
                total = returnTotal,
                refundMethod,
                returnStatus,
                restocked,
                orderTotal
            });
        });

        app.MapGet("/api/pos/returns", async (DateTime? from, DateTime? to, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            if (!await TableExistsAsync(connection, "sales_returns", ct))
                return Results.Ok(Array.Empty<object>());

            await using var command = new NpgsqlCommand("""
                SELECT r.id, r.return_number, r.order_id, o.order_number, r.created_at, COALESCE(r.reason,''),
                       r.refund_method, r.subtotal, r.tax_amount, r.total_amount, r.restock
                FROM public.sales_returns r
                JOIN public.orders o ON o.id=r.order_id
                WHERE r.organization_id=@org AND r.branch_id=@branch
                  AND r.created_at>=@from AND r.created_at<@to
                ORDER BY r.created_at DESC LIMIT 300
                """, connection);
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("from", from ?? DateTime.Today);
            command.Parameters.AddWithValue("to", (to ?? DateTime.Today).Date.AddDays(1));

            var rows = new List<object>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                rows.Add(new
                {
                    id = reader.GetGuid(0),
                    returnNumber = reader.GetInt64(1),
                    orderId = reader.GetGuid(2),
                    orderNumber = reader.GetInt64(3),
                    createdAt = reader.GetFieldValue<DateTimeOffset>(4),
                    reason = reader.GetString(5),
                    refundMethod = reader.GetString(6),
                    subtotal = reader.GetDecimal(7),
                    tax = reader.GetDecimal(8),
                    total = reader.GetDecimal(9),
                    restock = reader.GetBoolean(10)
                });

            return Results.Ok(rows);
        });
    }

    // ---------------------------------------------------------------------
    // Settings the receipt and the tax line need
    // ---------------------------------------------------------------------
    private static void MapSettings(
        WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        app.MapGet("/api/pos/settings", async (HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            var hasTax = await ColumnExistsAsync(connection, "branches", "tax_rate", ct);
            var hasShopName = await ColumnExistsAsync(connection, "branches", "shop_name", ct);

            var select = "SELECT "
                + (hasTax ? "COALESCE(tax_rate,0)" : "0::numeric")
                + (hasShopName ? ", COALESCE(shop_name,''), COALESCE(shop_address,''), COALESCE(shop_phone,''), COALESCE(shop_tax_number,'')" : ", ''::text, ''::text, ''::text, ''::text")
                + " FROM public.branches WHERE id=@branch AND organization_id=@org";

            await using var command = new NpgsqlCommand(select, connection);
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("org", context.OrganizationId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return Results.NotFound(new { message = "الفرع غير موجود." });

            return Results.Ok(new
            {
                taxRate = reader.GetDecimal(0),
                shopName = reader.GetString(1),
                shopAddress = reader.GetString(2),
                shopPhone = reader.GetString(3),
                shopTaxNumber = reader.GetString(4)
            });
        });
    }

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

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------
    private static IResult Denied(HttpRequest request) =>
        HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    private static bool HasBearerToken(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) &&
        string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(header.Parameter);

    public static async Task<bool> TableExistsAsync(NpgsqlConnection connection, string table, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection);
        command.Parameters.AddWithValue("name", "public." + table);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? false);
    }

    public static async Task<bool> ColumnExistsAsync(NpgsqlConnection connection, string table, string column, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS(
                SELECT 1 FROM information_schema.columns
                WHERE table_schema='public' AND table_name=@table AND column_name=@column)
            """, connection);
        command.Parameters.AddWithValue("table", table);
        command.Parameters.AddWithValue("column", column);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? false);
    }

    private static async Task<ShiftSummary?> LoadOpenShiftAsync(NpgsqlConnection connection, UserContext context, CancellationToken ct)
    {
        Guid id;
        DateTimeOffset openedAt;
        decimal openingFloat;
        string openedBy;
        await using (var command = new NpgsqlCommand("""
            SELECT id, opened_at, opening_float, COALESCE(opened_by_name,'')
            FROM public.cash_shifts
            WHERE organization_id=@org AND branch_id=@branch AND status='open'
            ORDER BY opened_at DESC LIMIT 1
            """, connection))
        {
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            id = reader.GetGuid(0);
            openedAt = reader.GetFieldValue<DateTimeOffset>(1);
            openingFloat = reader.GetDecimal(2);
            openedBy = reader.GetString(3);
        }

        var totals = await ShiftTotalsAsync(connection, context, id, ct);
        var expected = openingFloat + totals.CashSales - totals.CashRefunds;
        return new ShiftSummary(
            id, openedAt, openingFloat, openedBy, null, null, expected, null,
            "open", totals.Orders, totals.TotalSales, totals.CashSales, totals.OtherSales,
            totals.Refunds, totals.CashRefunds);
    }

    private static async Task<ShiftTotals> ShiftTotalsAsync(NpgsqlConnection connection, UserContext context, Guid shiftId, CancellationToken ct)
    {
        int orders = 0;
        decimal totalSales = 0, cashSales = 0;
        var hasPaymentMethod = await ColumnExistsAsync(connection, "orders", "payment_method", ct);

        await using (var command = new NpgsqlCommand("""
            SELECT COUNT(*)::int,
                   COALESCE(SUM(total_amount),0),
                   COALESCE(SUM(total_amount) FILTER (WHERE payment_method='cash'),0)
            FROM public.orders
            WHERE organization_id=@org AND branch_id=@branch AND shift_id=@shift
              AND status IN ('completed','served')
            """, connection))
        {
            command.Parameters.AddWithValue("org", context.OrganizationId);
            command.Parameters.AddWithValue("branch", context.BranchId);
            command.Parameters.AddWithValue("shift", shiftId);
            if (!hasPaymentMethod)
            {
                // Without the payment_method column every sale counts as cash, which is
                // what the drawer did before this migration.
                await using var fallback = new NpgsqlCommand("""
                    SELECT COUNT(*)::int, COALESCE(SUM(total_amount),0)
                    FROM public.orders
                    WHERE organization_id=@org AND branch_id=@branch AND shift_id=@shift
                      AND status IN ('completed','served')
                    """, connection);
                fallback.Parameters.AddWithValue("org", context.OrganizationId);
                fallback.Parameters.AddWithValue("branch", context.BranchId);
                fallback.Parameters.AddWithValue("shift", shiftId);
                await using var fallbackReader = await fallback.ExecuteReaderAsync(ct);
                if (await fallbackReader.ReadAsync(ct))
                {
                    orders = fallbackReader.GetInt32(0);
                    totalSales = fallbackReader.GetDecimal(1);
                    cashSales = totalSales;
                }
            }
            else
            {
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    orders = reader.GetInt32(0);
                    totalSales = reader.GetDecimal(1);
                    cashSales = reader.GetDecimal(2);
                }
            }
        }

        decimal refunds = 0, cashRefunds = 0;
        if (await TableExistsAsync(connection, "sales_returns", ct))
        {
            await using var refundCmd = new NpgsqlCommand("""
                SELECT COALESCE(SUM(total_amount),0),
                       COALESCE(SUM(total_amount) FILTER (WHERE refund_method='cash'),0)
                FROM public.sales_returns
                WHERE organization_id=@org AND branch_id=@branch AND shift_id=@shift
                """, connection);
            refundCmd.Parameters.AddWithValue("org", context.OrganizationId);
            refundCmd.Parameters.AddWithValue("branch", context.BranchId);
            refundCmd.Parameters.AddWithValue("shift", shiftId);
            await using var reader = await refundCmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                refunds = reader.GetDecimal(0);
                cashRefunds = reader.GetDecimal(1);
            }
        }

        return new ShiftTotals(orders, totalSales, cashSales, totalSales - cashSales, refunds, cashRefunds);
    }
}

public sealed record ShiftSummary(
    Guid Id,
    DateTimeOffset OpenedAt,
    decimal OpeningFloat,
    string OpenedBy,
    DateTimeOffset? ClosedAt,
    decimal? CountedCash,
    decimal? ExpectedCash,
    decimal? Difference,
    string Status,
    int Orders,
    decimal TotalSales,
    decimal CashSales,
    decimal OtherSales,
    decimal Refunds,
    decimal CashRefunds);

public sealed record ShiftTotals(int Orders, decimal TotalSales, decimal CashSales, decimal OtherSales, decimal Refunds, decimal CashRefunds);

public sealed record ShiftOpenInput(decimal OpeningFloat, string? OpenedByName = null, string? Notes = null);

public sealed record ShiftCloseInput(decimal CountedCash, string? ClosedByName = null, string? Notes = null);

public sealed record ReturnItemInput(Guid OrderItemId, decimal Quantity);

public sealed record ReturnInput(Guid OrderId, string? Reason, string RefundMethod, bool Restock, List<ReturnItemInput> Items);

public sealed record MethodLine(string Method, int Count, decimal Amount);

public sealed record DayAggregate(
    int Orders,
    decimal Subtotal,
    decimal Discounts,
    decimal Tax,
    decimal Gross,
    int Returns,
    decimal ReturnsTotal,
    decimal ReturnsTax,
    List<MethodLine> Methods);

public sealed record BranchSettingsInput(
    decimal TaxRate,
    string? ShopName = null,
    string? ShopAddress = null,
    string? ShopPhone = null,
    string? ShopTaxNumber = null);
