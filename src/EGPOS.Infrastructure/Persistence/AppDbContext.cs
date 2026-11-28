using EGPOS.Domain;
using Microsoft.EntityFrameworkCore;

namespace EGPOS.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<PosCategory> PosCategories => Set<PosCategory>();
    public DbSet<PosProduct> PosProducts => Set<PosProduct>();
    public DbSet<PosTable> PosTables => Set<PosTable>();
    public DbSet<PosBusinessDay> PosBusinessDays => Set<PosBusinessDay>();
    public DbSet<PosOrder> PosOrders => Set<PosOrder>();
    public DbSet<PosOrderItem> PosOrderItems => Set<PosOrderItem>();
    public DbSet<PosPayment> PosPayments => Set<PosPayment>();
    public DbSet<PosReservation> PosReservations => Set<PosReservation>();
    public DbSet<PosUser> PosUsers => Set<PosUser>();
    public DbSet<PosPermission> PosPermissions => Set<PosPermission>();
    public DbSet<PosUserPermission> PosUserPermissions => Set<PosUserPermission>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<PosCategory>(e =>
        {
            e.ToTable("pos_categories");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<PosProduct>(e =>
        {
            e.ToTable("pos_products");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(180).IsRequired();
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.Property(x => x.Station).HasMaxLength(30);
            e.HasOne(x => x.Category).WithMany(x => x.Products).HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.IsActive, x.CategoryId });
        });

        modelBuilder.Entity<PosTable>(e =>
        {
            e.ToTable("pos_tables");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.Zone).HasMaxLength(20).IsRequired();
            e.HasIndex(x => new { x.IsActive, x.Zone, x.SortOrder });
        });

        modelBuilder.Entity<PosBusinessDay>(e =>
        {
            e.ToTable("pos_business_days");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.IsClosed, x.OpenedAt });
        });

        modelBuilder.Entity<PosOrder>(e =>
        {
            e.ToTable("pos_orders");
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasMaxLength(20).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.CustomerName).HasMaxLength(160);
            e.Property(x => x.CustomerPhone).HasMaxLength(40);
            e.Property(x => x.DeliveryAddress).HasMaxLength(500);
            e.Property(x => x.DiscountType).HasMaxLength(20);
            foreach (var property in new[] { nameof(PosOrder.DeliveryFee), nameof(PosOrder.Subtotal), nameof(PosOrder.DiscountValue), nameof(PosOrder.DiscountAmount), nameof(PosOrder.Total) })
                e.Property<decimal>(property).HasPrecision(12, 2);
            e.HasOne(x => x.Table).WithMany(x => x.Orders).HasForeignKey(x => x.TableId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.BusinessDay).WithMany(x => x.Orders).HasForeignKey(x => x.BusinessDayId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.BusinessDayId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.Status, x.Type, x.CreatedAt });
        });

        modelBuilder.Entity<PosOrderItem>(e =>
        {
            e.ToTable("pos_order_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.ProductName).HasMaxLength(180).IsRequired();
            e.Property(x => x.Station).HasMaxLength(30);
            e.Property(x => x.UnitPrice).HasPrecision(12, 2);
            e.Property(x => x.Quantity).HasPrecision(12, 3);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasOne(x => x.Order).WithMany(x => x.Items).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.OrderId, x.AddedAt });
        });

        modelBuilder.Entity<PosPayment>(e =>
        {
            e.ToTable("pos_payments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Method).HasMaxLength(30).IsRequired();
            e.Property(x => x.Amount).HasPrecision(12, 2);
            e.Property(x => x.AmountReceived).HasPrecision(12, 2);
            e.Property(x => x.ChangeGiven).HasPrecision(12, 2);
            e.HasOne(x => x.Order).WithMany(x => x.Payments).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PosReservation>(e =>
        {
            e.ToTable("pos_reservations");
            e.HasKey(x => x.Id);
            e.Property(x => x.CustomerName).HasMaxLength(160).IsRequired();
            e.Property(x => x.CustomerPhone).HasMaxLength(40);
            e.Property(x => x.Status).HasMaxLength(20);
            e.HasOne(x => x.Table).WithMany(x => x.Reservations).HasForeignKey(x => x.TableId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.TableId, x.ReservedFor, x.Status });
        });

        modelBuilder.Entity<PosUser>(e =>
        {
            e.ToTable("pos_users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Username).HasMaxLength(80).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.Username).IsUnique();
        });

        modelBuilder.Entity<PosPermission>(e =>
        {
            e.ToTable("pos_permissions");
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(80);
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
        });

        modelBuilder.Entity<PosUserPermission>(e =>
        {
            e.ToTable("pos_user_permissions");
            e.HasKey(x => new { x.UserId, x.PermissionCode });
            e.HasOne(x => x.User).WithMany(x => x.Permissions).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Permission).WithMany(x => x.Users).HasForeignKey(x => x.PermissionCode).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
