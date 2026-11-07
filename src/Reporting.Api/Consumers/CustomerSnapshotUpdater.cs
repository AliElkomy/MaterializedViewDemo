using Microsoft.EntityFrameworkCore;
using Reporting.Api.Data;

namespace Reporting.Api.Consumers;

/// <summary>
/// Shared logic for CustomerRegistered / CustomerRenamed:
/// upsert the snapshot (ignoring stale versions) and push the name into the denormalized rows.
/// </summary>
public static class CustomerSnapshotUpdater
{
    public static async Task ApplyAsync(ReportingDbContext db, Guid customerId, string name, long version)
    {
        // Snapshot + propagation in ONE transaction, so a retry can never leave them out of sync
        await using var tx = await db.Database.BeginTransactionAsync();

        var snap = await db.Customers.FindAsync(customerId);

        if (snap is null)
        {
            db.Customers.Add(new CustomerSnapshot { CustomerId = customerId, Name = name, Version = version });
        }
        else if (version > snap.Version)
        {
            snap.Name = name;
            snap.Version = version;
        }
        else
        {
            return; // stale or duplicate event: ignore
        }

        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        await db.OrderReport
            .Where(r => r.CustomerId == customerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.CustomerName, name)
                .SetProperty(r => r.LastUpdatedUtc, now));

        await tx.CommitAsync();
    }
}
