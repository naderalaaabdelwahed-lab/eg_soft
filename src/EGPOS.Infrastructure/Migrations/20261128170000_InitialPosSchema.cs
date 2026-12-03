using EGPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EGPOS.Infrastructure.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261128170000_InitialPosSchema")]
public sealed class InitialPosSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The production EG SOFT database uses the current public schema. Never create
        // a parallel legacy pos_* schema there.
        migrationBuilder.Sql("""
            DO $egpos_guard$
            BEGIN
                IF to_regclass('public.products') IS NOT NULL
                   AND to_regclass('public.orders') IS NOT NULL THEN
                    RAISE EXCEPTION
                        'The legacy POS migration is blocked: this database already contains the EG SOFT public schema. Map the application to the existing schema instead of creating pos_* tables.';
                END IF;
            END
            $egpos_guard$;
            """);

        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pos_categories (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(120) NOT NULL,
                "IsActive" boolean NOT NULL,
                "SortOrder" integer NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_pos_categories_Name" ON pos_categories ("Name");

            CREATE TABLE IF NOT EXISTS pos_business_days (
                "Id" uuid PRIMARY KEY,
                "OpenedAt" timestamptz NOT NULL,
                "ClosedAt" timestamptz NULL,
                "IsClosed" boolean NOT NULL,
                "SalesSnapshotJson" text NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_pos_business_days_IsClosed_OpenedAt" ON pos_business_days ("IsClosed", "OpenedAt");

            CREATE TABLE IF NOT EXISTS pos_tables (
                "Id" uuid PRIMARY KEY,
                "Name" varchar(80) NOT NULL,
                "Zone" varchar(20) NOT NULL,
                "SortOrder" integer NOT NULL,
                "IsActive" boolean NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_pos_tables_IsActive_Zone_SortOrder" ON pos_tables ("IsActive", "Zone", "SortOrder");

            CREATE TABLE IF NOT EXISTS pos_users (
                "Id" uuid PRIMARY KEY,
                "Username" varchar(80) NOT NULL,
                "DisplayName" varchar(160) NOT NULL,
                "PasswordHash" varchar(500) NOT NULL,
                "IsActive" boolean NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_pos_users_Username" ON pos_users ("Username");

            CREATE TABLE IF NOT EXISTS pos_permissions (
                "Code" varchar(80) PRIMARY KEY,
                "Name" varchar(160) NOT NULL
            );

            CREATE TABLE IF NOT EXISTS pos_user_permissions (
                "UserId" uuid NOT NULL REFERENCES pos_users ("Id") ON DELETE CASCADE,
                "PermissionCode" varchar(80) NOT NULL REFERENCES pos_permissions ("Code") ON DELETE CASCADE,
                PRIMARY KEY ("UserId", "PermissionCode")
            );

            INSERT INTO pos_permissions ("Code", "Name") VALUES
                ('salesView', 'عرض تقارير المبيعات'),
                ('discountApply', 'تطبيق الخصومات'),
                ('itemsRemove', 'حذف أو تقليل الأصناف'),
                ('tableEmpty', 'إفراغ طاولة'),
                ('tableTransfer', 'نقل طاولة كاملة'),
                ('itemsTransfer', 'نقل أصناف بين الطاولات'),
                ('tableMerge', 'دمج الطاولات'),
                ('orderFinish', 'إنهاء الطلب وتحصيل الدفع'),
                ('receiptPrint', 'طباعة الفاتورة'),
                ('canCloseDay', 'إغلاق يوم العمل')
            ON CONFLICT ("Code") DO NOTHING;

            CREATE TABLE IF NOT EXISTS pos_products (
                "Id" uuid PRIMARY KEY,
                "CategoryId" uuid NULL REFERENCES pos_categories ("Id") ON DELETE SET NULL,
                "Name" varchar(180) NOT NULL,
                "Price" numeric(12,2) NOT NULL,
                "Station" varchar(30) NOT NULL,
                "IsActive" boolean NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_pos_products_IsActive_CategoryId" ON pos_products ("IsActive", "CategoryId");

            CREATE TABLE IF NOT EXISTS pos_orders (
                "Id" uuid PRIMARY KEY,
                "Number" bigint NOT NULL,
                "Type" varchar(20) NOT NULL,
                "Status" varchar(20) NOT NULL,
                "TableId" uuid NULL REFERENCES pos_tables ("Id") ON DELETE SET NULL,
                "BusinessDayId" uuid NOT NULL REFERENCES pos_business_days ("Id") ON DELETE RESTRICT,
                "CustomerName" varchar(160) NULL,
                "CustomerPhone" varchar(40) NULL,
                "DeliveryAddress" varchar(500) NULL,
                "DeliveryFee" numeric(12,2) NOT NULL,
                "Subtotal" numeric(12,2) NOT NULL,
                "DiscountType" varchar(20) NOT NULL,
                "DiscountValue" numeric(12,2) NOT NULL,
                "DiscountAmount" numeric(12,2) NOT NULL,
                "Total" numeric(12,2) NOT NULL,
                "IsInvoicePrinted" boolean NOT NULL,
                "CreatedAt" timestamptz NOT NULL,
                "UpdatedAt" timestamptz NOT NULL,
                "ClosedAt" timestamptz NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_pos_orders_BusinessDayId_Number" ON pos_orders ("BusinessDayId", "Number");
            CREATE INDEX IF NOT EXISTS "IX_pos_orders_Status_Type_CreatedAt" ON pos_orders ("Status", "Type", "CreatedAt");

            CREATE TABLE IF NOT EXISTS pos_order_items (
                "Id" uuid PRIMARY KEY,
                "OrderId" uuid NOT NULL REFERENCES pos_orders ("Id") ON DELETE CASCADE,
                "ProductId" uuid NULL REFERENCES pos_products ("Id") ON DELETE SET NULL,
                "ProductName" varchar(180) NOT NULL,
                "Station" varchar(30) NOT NULL,
                "UnitPrice" numeric(12,2) NOT NULL,
                "Quantity" numeric(12,3) NOT NULL,
                "Note" varchar(500) NULL,
                "IsVoided" boolean NOT NULL,
                "AddedAt" timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_pos_order_items_OrderId_AddedAt" ON pos_order_items ("OrderId", "AddedAt");

            CREATE TABLE IF NOT EXISTS pos_payments (
                "Id" uuid PRIMARY KEY,
                "OrderId" uuid NOT NULL REFERENCES pos_orders ("Id") ON DELETE CASCADE,
                "Method" varchar(30) NOT NULL,
                "Amount" numeric(12,2) NOT NULL,
                "AmountReceived" numeric(12,2) NOT NULL,
                "ChangeGiven" numeric(12,2) NOT NULL,
                "PaidAt" timestamptz NOT NULL
            );

            CREATE TABLE IF NOT EXISTS pos_reservations (
                "Id" uuid PRIMARY KEY,
                "TableId" uuid NOT NULL REFERENCES pos_tables ("Id") ON DELETE CASCADE,
                "CustomerName" varchar(160) NOT NULL,
                "CustomerPhone" varchar(40) NULL,
                "ReservedFor" timestamptz NOT NULL,
                "Status" varchar(20) NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_pos_reservations_TableId_ReservedFor_Status" ON pos_reservations ("TableId", "ReservedFor", "Status");
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Intentionally non-destructive: POS data must never be dropped by an automatic rollback.
    }
}
