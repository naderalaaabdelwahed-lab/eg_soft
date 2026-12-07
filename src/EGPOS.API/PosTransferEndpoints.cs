using System.Net.Http.Headers;
using Npgsql;

namespace EGPOS.API;

/// <summary>
/// Moves items from one table order to another: the whole order or part of the
/// quantities. The source order keeps whatever is left, the target order receives
/// the moved lines, and both totals are recalculated from their items.
/// </summary>
internal static class PosTransferEndpoints
{
    private static readonly string[] OpenStatuses = ["open", "held", "sent", "preparing", "ready"];

    public static void MapOrderTransfer(
        this WebApplication app,
        NpgsqlDataSource dataSource,
        Func<HttpRequest, CancellationToken, Task<UserContext?>> resolveUser)
    {
        app.MapPost("/api/pos/orders/{id:guid}/transfer", async (Guid id, OrderTransferInput input, HttpRequest request, CancellationToken ct) =>
        {
            var context = await resolveUser(request, ct);
            if (context is null) return Denied(request);

            if (input.Items is null || input.Items.Count == 0)
                return Results.BadRequest(new { message = "اختَر صنفًا واحدًا على الأقل للنقل." });
            if (input.Items.Any(i => i.Quantity <= 0))
                return Results.BadRequest(new { message = "الكمية المنقولة لازم تكون أكبر من صفر." });
            if (input.TargetTableId == Guid.Empty)
                return Results.BadRequest(new { message = "اختَر الطاولة اللي هينتقل لها الطلب." });

            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            // ---------- source order ----------
            long sourceNumber;
            string sourceStatus;
            string orderType;
            Guid? sourceTableId;
            decimal oldSubtotal, oldDiscount, oldTax, oldTotal;
            await using (var command = new NpgsqlCommand("""
                SELECT order_number, status, order_type, table_id, subtotal, discount_amount, tax_amount, total_amount
                FROM public.orders
                WHERE id=@id AND organization_id=@org AND branch_id=@branch
                FOR UPDATE
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("id", id);
                command.Parameters.AddWithValue("org", context.OrganizationId);
                command.Parameters.AddWithValue("branch", context.BranchId);
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Results.NotFound(new { message = "الطلب غير موجود في هذا الفرع." });
                sourceNumber = reader.GetInt64(0);
                sourceStatus = reader.GetString(1);
                orderType = reader.GetString(2);
                sourceTableId = reader.IsDBNull(3) ? null : reader.GetGuid(3);
                oldSubtotal = reader.GetDecimal(4);
                oldDiscount = reader.GetDecimal(5);
                oldTax = reader.GetDecimal(6);
                oldTotal = reader.GetDecimal(7);
            }

            if (!OpenStatuses.Contains(sourceStatus))
                return Results.BadRequest(new { message = "الطلب مقفول، مينفعش ننقل منه." });
            if (sourceTableId is null)
                return Results.BadRequest(new { message = "الطلب مش مربوط بطاولة." });
            if (sourceTableId == input.TargetTableId)
                return Results.BadRequest(new { message = "الطاولة المستقبلة هي نفس طاولة الطلب." });

            // ---------- target table ----------
            string targetTableNumber;
            await using (var command = new NpgsqlCommand("""
                SELECT t.table_number
                FROM public.dining_tables t
                JOIN public.dining_areas a ON a.id = t.area_id
                WHERE t.id=@table AND a.organization_id=@org AND a.branch_id=@branch AND t.is_active
                FOR UPDATE OF t
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("table", input.TargetTableId);
                command.Parameters.AddWithValue("org", context.OrganizationId);
                command.Parameters.AddWithValue("branch", context.BranchId);
                var value = await command.ExecuteScalarAsync(ct);
                if (value is not string number)
                    return Results.BadRequest(new { message = "الطاولة المستقبلة غير موجودة في هذا الفرع." });
                targetTableNumber = number;
            }

            // ---------- source items ----------
            var items = new Dictionary<Guid, (Guid? ProductId, Guid? StationId, string Name, decimal Quantity, decimal UnitPrice)>();
            await using (var command = new NpgsqlCommand("""
                SELECT id, product_id, prep_station_id, product_name_snapshot, quantity, unit_price
                FROM public.order_items
                WHERE order_id=@order
                FOR UPDATE
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("order", id);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    items[reader.GetGuid(0)] = (
                        reader.IsDBNull(1) ? null : reader.GetGuid(1),
                        reader.IsDBNull(2) ? null : reader.GetGuid(2),
                        reader.GetString(3),
                        reader.GetDecimal(4),
                        reader.GetDecimal(5));
                }
            }

            // Repeated lines for the same item add up, so the caller cannot move more
            // than what is actually on the source order.
            var requested = new Dictionary<Guid, decimal>();
            foreach (var line in input.Items)
                requested[line.OrderItemId] = requested.GetValueOrDefault(line.OrderItemId) + line.Quantity;

            foreach (var (itemId, quantity) in requested)
            {
                if (!items.TryGetValue(itemId, out var item))
                    return Results.BadRequest(new { message = "في صنف مش موجود في الطلب الأصلي." });
                if (quantity > item.Quantity)
                    return Results.BadRequest(new { message = $"الكمية المطلوبة من «{item.Name}» أكبر من الموجود في الطلب." });
            }

            // ---------- target order ----------
            // A table that already has an open order is not offered as a destination:
            // the transfer goes to a free table and starts its order there.
            await using (var command = new NpgsqlCommand("""
                SELECT 1
                FROM public.orders
                WHERE organization_id=@org AND branch_id=@branch AND table_id=@table AND status = ANY(@statuses)
                LIMIT 1
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("org", context.OrganizationId);
                command.Parameters.AddWithValue("branch", context.BranchId);
                command.Parameters.AddWithValue("table", input.TargetTableId);
                command.Parameters.AddWithValue("statuses", OpenStatuses);
                if (await command.ExecuteScalarAsync(ct) is not null)
                    return Results.BadRequest(new { message = $"الطاولة {targetTableNumber} فيها طلب مفتوح. اختَر طاولة فاضية." });
            }

            long targetNumber;
            await using (var numberCommand = new NpgsqlCommand("""
                SELECT COALESCE(MAX(order_number),0)+1
                FROM public.orders
                WHERE organization_id=@org AND branch_id=@branch
                """, connection, transaction))
            {
                numberCommand.Parameters.AddWithValue("org", context.OrganizationId);
                numberCommand.Parameters.AddWithValue("branch", context.BranchId);
                targetNumber = (long)(await numberCommand.ExecuteScalarAsync(ct) ?? 0L);
            }

            Guid targetOrderId;
            await using (var insertCommand = new NpgsqlCommand("""
                INSERT INTO public.orders(organization_id,branch_id,order_number,order_type,table_id,status,subtotal,discount_amount,tax_amount,total_amount)
                VALUES(@org,@branch,@num,@type,@table,'open',0,0,0,0)
                RETURNING id
                """, connection, transaction))
            {
                insertCommand.Parameters.AddWithValue("org", context.OrganizationId);
                insertCommand.Parameters.AddWithValue("branch", context.BranchId);
                insertCommand.Parameters.AddWithValue("num", targetNumber);
                insertCommand.Parameters.AddWithValue("type", orderType);
                insertCommand.Parameters.AddWithValue("table", input.TargetTableId);
                targetOrderId = (Guid)(await insertCommand.ExecuteScalarAsync(ct) ?? Guid.Empty);
            }

            // ---------- move the lines ----------
            decimal movedValue = 0;
            decimal movedUnits = 0;
            foreach (var (itemId, quantity) in requested)
            {
                var item = items[itemId];
                movedValue += item.UnitPrice * quantity;
                movedUnits += quantity;

                var remaining = item.Quantity - quantity;
                if (remaining <= 0)
                {
                    await using var delete = new NpgsqlCommand("DELETE FROM public.order_items WHERE id=@id", connection, transaction);
                    delete.Parameters.AddWithValue("id", itemId);
                    await delete.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    await using var update = new NpgsqlCommand("UPDATE public.order_items SET quantity=@qty, line_total=@line WHERE id=@id", connection, transaction);
                    update.Parameters.AddWithValue("id", itemId);
                    update.Parameters.AddWithValue("qty", remaining);
                    update.Parameters.AddWithValue("line", item.UnitPrice * remaining);
                    await update.ExecuteNonQueryAsync(ct);
                }

                await using var insert = new NpgsqlCommand("""
                    INSERT INTO public.order_items(order_id,product_id,prep_station_id,product_name_snapshot,quantity,unit_price,discount_amount,tax_amount,line_total,kitchen_status)
                    VALUES(@order,@product,@station,@name,@qty,@price,0,0,@line,'new')
                    """, connection, transaction);
                insert.Parameters.AddWithValue("order", targetOrderId);
                insert.Parameters.AddWithValue("product", (object?)item.ProductId ?? DBNull.Value);
                insert.Parameters.AddWithValue("station", (object?)item.StationId ?? DBNull.Value);
                insert.Parameters.AddWithValue("name", item.Name);
                insert.Parameters.AddWithValue("qty", quantity);
                insert.Parameters.AddWithValue("price", item.UnitPrice);
                insert.Parameters.AddWithValue("line", item.UnitPrice * quantity);
                await insert.ExecuteNonQueryAsync(ct);
            }

            // ---------- totals ----------
            var taxRate = await ReadTaxRateAsync(connection, transaction, context, ct);
            var sourceTotals = await RecalculateAsync(connection, transaction, id, oldSubtotal, oldDiscount, oldTax, oldTotal, taxRate, ct);
            var targetTotals = await RecalculateAsync(connection, transaction, targetOrderId, 0m, 0m, 0m, 0m, taxRate, ct);

            // ---------- tables ----------
            await SetTableStatusAsync(connection, transaction, input.TargetTableId, "occupied", ct);
            var sourceRemainingItems = await CountItemsAsync(connection, transaction, id, ct);

            await transaction.CommitAsync(ct);

            return Results.Ok(new
            {
                sourceOrderId = id,
                sourceOrderNumber = sourceNumber,
                sourceTotal = sourceTotals.Total,
                sourceRemainingItems,
                sourceEmpty = sourceRemainingItems == 0,
                targetOrderId,
                targetOrderNumber = targetNumber,
                targetTableNumber,
                targetTotal = targetTotals.Total,
                movedValue,
                movedUnits
            });
        });
    }

    /// <summary>
    /// Recomputes subtotal, tax and total from the order's own lines. The delivery
    /// fee is not a column on the order, so it is derived from the old figures and
    /// carried over unchanged.
    /// </summary>
    private static async Task<(decimal Subtotal, decimal Discount, decimal Tax, decimal Total)> RecalculateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid orderId,
        decimal oldSubtotal,
        decimal oldDiscount,
        decimal oldTax,
        decimal oldTotal,
        decimal taxRate,
        CancellationToken ct)
    {
        decimal subtotal;
        await using (var command = new NpgsqlCommand("SELECT COALESCE(SUM(quantity*unit_price),0) FROM public.order_items WHERE order_id=@order", connection, transaction))
        {
            command.Parameters.AddWithValue("order", orderId);
            subtotal = (decimal)(await command.ExecuteScalarAsync(ct) ?? 0m);
        }

        var deliveryFee = Math.Max(0m, oldTotal - oldSubtotal + oldDiscount - oldTax);
        var discount = Math.Clamp(oldDiscount, 0m, subtotal);
        var tax = Math.Round(Math.Max(0m, subtotal - discount) * taxRate / 100m, 2, MidpointRounding.AwayFromZero);
        var total = subtotal - discount + tax + deliveryFee;

        await using var update = new NpgsqlCommand("""
            UPDATE public.orders
            SET subtotal=@sub, discount_amount=@discount, tax_amount=@tax, total_amount=@total
            WHERE id=@id
            """, connection, transaction);
        update.Parameters.AddWithValue("id", orderId);
        update.Parameters.AddWithValue("sub", subtotal);
        update.Parameters.AddWithValue("discount", discount);
        update.Parameters.AddWithValue("tax", tax);
        update.Parameters.AddWithValue("total", total);
        await update.ExecuteNonQueryAsync(ct);

        return (subtotal, discount, tax, total);
    }

    private static async Task<decimal> ReadTaxRateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, UserContext context, CancellationToken ct)
    {
        if (!await PosOperationsEndpoints.ColumnExistsAsync(connection, "branches", "tax_rate", ct))
            return 0m;

        await using var command = new NpgsqlCommand("SELECT COALESCE(tax_rate,0) FROM public.branches WHERE id=@branch AND organization_id=@org", connection, transaction);
        command.Parameters.AddWithValue("branch", context.BranchId);
        command.Parameters.AddWithValue("org", context.OrganizationId);
        return Convert.ToDecimal(await command.ExecuteScalarAsync(ct) ?? 0m);
    }

    private static async Task<int> CountItemsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid orderId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.order_items WHERE order_id=@order", connection, transaction);
        command.Parameters.AddWithValue("order", orderId);
        return (int)(await command.ExecuteScalarAsync(ct) ?? 0);
    }

    private static async Task SetTableStatusAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tableId, string status, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("UPDATE public.dining_tables SET status=@status WHERE id=@id", connection, transaction);
        command.Parameters.AddWithValue("id", tableId);
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static IResult Denied(HttpRequest request) =>
        HasBearerToken(request) ? Results.Forbid() : Results.Unauthorized();

    private static bool HasBearerToken(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) &&
        string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(header.Parameter);
}

public sealed record OrderTransferInput(Guid TargetTableId, List<OrderTransferItemInput> Items);

public sealed record OrderTransferItemInput(Guid OrderItemId, decimal Quantity);
