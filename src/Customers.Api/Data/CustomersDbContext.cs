using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Customers.Api.Data;

public class Customer
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public long Version { get; set; }   // bumped on every change, lets consumers ignore stale events
}

public class CustomersDbContext(DbContextOptions<CustomersDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Customer>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
        });

        b.AddInboxStateEntity();
        b.AddOutboxMessageEntity();
        b.AddOutboxStateEntity();
    }
}
