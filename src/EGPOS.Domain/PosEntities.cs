namespace EGPOS.Domain;

public sealed class PosCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public ICollection<PosProduct> Products { get; set; } = new List<PosProduct>();
}

public sealed class PosProduct
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? CategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Station { get; set; } = "Kitchen";
    public bool IsActive { get; set; } = true;
    public PosCategory? Category { get; set; }
}

public sealed class PosTable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Zone { get; set; } = "Indoor";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public ICollection<PosOrder> Orders { get; set; } = new List<PosOrder>();
    public ICollection<PosReservation> Reservations { get; set; } = new List<PosReservation>();
}

public sealed class PosBusinessDay
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    public bool IsClosed { get; set; }
    public string? SalesSnapshotJson { get; set; }
    public ICollection<PosOrder> Orders { get; set; } = new List<PosOrder>();
}

public sealed class PosOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long Number { get; set; }
    public string Type { get; set; } = "DineIn";
    public string Status { get; set; } = "Open";
    public Guid? TableId { get; set; }
    public Guid BusinessDayId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }
    public string? DeliveryAddress { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Subtotal { get; set; }
    public string DiscountType { get; set; } = "None";
    public decimal DiscountValue { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Total { get; set; }
    public bool IsInvoicePrinted { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    public PosTable? Table { get; set; }
    public PosBusinessDay? BusinessDay { get; set; }
    public ICollection<PosOrderItem> Items { get; set; } = new List<PosOrderItem>();
    public ICollection<PosPayment> Payments { get; set; } = new List<PosPayment>();
}

public sealed class PosOrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Guid? ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Station { get; set; } = "Kitchen";
    public decimal UnitPrice { get; set; }
    public decimal Quantity { get; set; } = 1;
    public string? Note { get; set; }
    public bool IsVoided { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
    public PosOrder? Order { get; set; }
    public PosProduct? Product { get; set; }
}

public sealed class PosPayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string Method { get; set; } = "Cash";
    public decimal Amount { get; set; }
    public decimal AmountReceived { get; set; }
    public decimal ChangeGiven { get; set; }
    public DateTimeOffset PaidAt { get; set; } = DateTimeOffset.UtcNow;
    public PosOrder? Order { get; set; }
}

public sealed class PosReservation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TableId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public DateTimeOffset ReservedFor { get; set; }
    public string Status { get; set; } = "Booked";
    public PosTable? Table { get; set; }
}

public sealed class PosUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public ICollection<PosUserPermission> Permissions { get; set; } = new List<PosUserPermission>();
}

public sealed class PosPermission
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ICollection<PosUserPermission> Users { get; set; } = new List<PosUserPermission>();
}

public sealed class PosUserPermission
{
    public Guid UserId { get; set; }
    public string PermissionCode { get; set; } = string.Empty;
    public PosUser? User { get; set; }
    public PosPermission? Permission { get; set; }
}
