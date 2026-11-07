using Microsoft.EntityFrameworkCore;

namespace Reporting.Api.Data;

/// <summary>The materialized view: one flat, pre-joined row per order.</summary>
public class OrderReportRow
{
    public Guid OrderId { get; set; }
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = "(unknown)";
    public decimal Total { get; set; }
    public decimal PaidAmount { get; set; }
    public string Status { get; set; } = OrderStatus.Unpaid;
    public DateTime? PlacedAtUtc { get; set; }
    public DateTime LastUpdatedUtc { get; set; }
    public byte[]? RowVersion { get; set; }   // optimistic concurrency between consumers
}

/// <summary>Local copy of the customer data we need (name), with a version for ordering.</summary>
public class CustomerSnapshot
{
    public Guid CustomerId { get; set; }
    public string Name { get; set; } = "";
    public long Version { get; set; }
}

/// <summary>Remembers which payments were already applied (idempotency).</summary>
public class AppliedPayment
{
    public Guid PaymentId { get; set; }
}

public static class OrderStatus
{
    public const string Unpaid = "Unpaid";
    public const string Partial = "Partial";
    public const string Paid = "Paid";

    public static string Compute(decimal total, decimal paid) =>
        paid <= 0 ? Unpaid
        : total > 0 && paid >= total ? Paid
        : Partial;
}

public class ReportingDbContext(DbContextOptions<ReportingDbContext> options) : DbContext(options)
{
    public DbSet<OrderReportRow> OrderReport => Set<OrderReportRow>();
    public DbSet<CustomerSnapshot> Customers => Set<CustomerSnapshot>();
    public DbSet<AppliedPayment> AppliedPayments => Set<AppliedPayment>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<OrderReportRow>(e =>
        {
            e.HasKey(x => x.OrderId);
            e.Property(x => x.Total).HasPrecision(18, 2);
            e.Property(x => x.PaidAmount).HasPrecision(18, 2);
            e.Property(x => x.CustomerName).HasMaxLength(200);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => x.CustomerId);
            e.HasIndex(x => x.PlacedAtUtc);
            e.HasIndex(x => x.Status);
        });

        b.Entity<CustomerSnapshot>(e =>
        {
            e.HasKey(x => x.CustomerId);
            e.Property(x => x.Name).HasMaxLength(200);
        });

        b.Entity<AppliedPayment>().HasKey(x => x.PaymentId);
    }
}
