using Contracts;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Reporting.Api.Data;

namespace Reporting.Api.Consumers;

public class OrderPlacedConsumer(ReportingDbContext db) : IConsumer<OrderPlaced>
{
    public async Task Consume(ConsumeContext<OrderPlaced> context)
    {
        var m = context.Message;

        // The row may already exist (a payment can arrive before its order)
        var row = await db.OrderReport.FindAsync(m.OrderId);
        if (row is null)
        {
            row = new OrderReportRow { OrderId = m.OrderId };
            db.OrderReport.Add(row);
        }

        var customerName = await db.Customers
            .Where(c => c.CustomerId == m.CustomerId)
            .Select(c => c.Name)
            .FirstOrDefaultAsync();

        row.CustomerId = m.CustomerId;
        row.CustomerName = customerName ?? "(unknown)";   // fixed later when the customer event arrives
        row.Total = m.Total;
        row.PlacedAtUtc = m.PlacedAtUtc;
        row.Status = OrderStatus.Compute(row.Total, row.PaidAmount);
        row.LastUpdatedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync();
    }
}

public class PaymentReceivedConsumer(ReportingDbContext db) : IConsumer<PaymentReceived>
{
    public async Task Consume(ConsumeContext<PaymentReceived> context)
    {
        var m = context.Message;

        // Idempotency: the same payment must never be counted twice
        if (await db.AppliedPayments.AnyAsync(p => p.PaymentId == m.PaymentId))
            return;

        var row = await db.OrderReport.FindAsync(m.OrderId);
        if (row is null)
        {
            // Payment arrived before the order: create a placeholder row, OrderPlaced will fill it in
            row = new OrderReportRow { OrderId = m.OrderId };
            db.OrderReport.Add(row);
        }

        row.PaidAmount += m.Amount;
        row.Status = OrderStatus.Compute(row.Total, row.PaidAmount);
        row.LastUpdatedUtc = DateTime.UtcNow;

        db.AppliedPayments.Add(new AppliedPayment { PaymentId = m.PaymentId });

        // Row update + idempotency marker are saved together
        await db.SaveChangesAsync();
    }
}

public class CustomerRegisteredConsumer(ReportingDbContext db) : IConsumer<CustomerRegistered>
{
    public Task Consume(ConsumeContext<CustomerRegistered> context) =>
        CustomerSnapshotUpdater.ApplyAsync(db, context.Message.CustomerId, context.Message.Name, context.Message.Version);
}

public class CustomerRenamedConsumer(ReportingDbContext db) : IConsumer<CustomerRenamed>
{
    public Task Consume(ConsumeContext<CustomerRenamed> context) =>
        CustomerSnapshotUpdater.ApplyAsync(db, context.Message.CustomerId, context.Message.Name, context.Message.Version);
}
