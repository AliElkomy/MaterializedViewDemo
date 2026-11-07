using MassTransit;
using Microsoft.EntityFrameworkCore;
using Reporting.Api.Consumers;
using Reporting.Api.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ReportingDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("ReportingDb")));

builder.Services.AddHttpClient();

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<OrderPlacedConsumer>();
    x.AddConsumer<PaymentReceivedConsumer>();
    x.AddConsumer<CustomerRegisteredConsumer>();
    x.AddConsumer<CustomerRenamedConsumer>();

    x.UsingRabbitMq((ctx, cfg) =>
    {
        cfg.Host(builder.Configuration["RabbitMq:Host"] ?? "localhost", "/", h =>
        {
            h.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
            h.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
        });

        // Concurrent consumers may touch the same row (or insert the same placeholder):
        // a failed attempt is simply retried and then sees the committed state.
        cfg.UseMessageRetry(r => r.Exponential(
            retryLimit: 5,
            minInterval: TimeSpan.FromSeconds(1),
            maxInterval: TimeSpan.FromSeconds(30),
            intervalDelta: TimeSpan.FromSeconds(2)));

        cfg.ConfigureEndpoints(ctx);
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ReportingDbContext>();
    await db.Database.EnsureCreatedAsync();
}

// ---------------------------------------------------------------------------
// The report: ONE table, no joins, no calls to other services
// ---------------------------------------------------------------------------
app.MapGet("/reports/sales", async (ReportingDbContext db, DateTime? from, DateTime? to, string? status) =>
{
    var q = db.OrderReport.AsNoTracking().AsQueryable();
    if (from is not null) q = q.Where(r => r.PlacedAtUtc >= from);
    if (to is not null) q = q.Where(r => r.PlacedAtUtc <= to);
    if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);

    var result = await q
        .GroupBy(r => new { r.CustomerId, r.CustomerName })
        .Select(g => new
        {
            g.Key.CustomerId,
            g.Key.CustomerName,
            Orders = g.Count(),
            TotalSales = g.Sum(x => x.Total),
            TotalPaid = g.Sum(x => x.PaidAmount),
            LastUpdatedUtc = g.Max(x => x.LastUpdatedUtc)
        })
        .OrderByDescending(x => x.TotalSales)
        .ToListAsync();

    return Results.Ok(result);
});

// Raw rows of the view (handy for checking what the consumers built)
app.MapGet("/reports/orders", async (ReportingDbContext db, Guid? customerId) =>
{
    var q = db.OrderReport.AsNoTracking().AsQueryable();
    if (customerId is not null) q = q.Where(r => r.CustomerId == customerId);

    var rows = await q
        .OrderByDescending(r => r.PlacedAtUtc)
        .Select(r => new
        {
            r.OrderId, r.CustomerId, r.CustomerName, r.Total,
            r.PaidAmount, r.Status, r.PlacedAtUtc, r.LastUpdatedUtc
        })
        .ToListAsync();

    return Results.Ok(rows);
});

// ---------------------------------------------------------------------------
// Rebuild: the view is derived data. Clear it, ask every source service to
// re-emit its current state as events, and let the consumers rebuild it.
// (Consumers accept events in any order, so the three calls need no sequencing.)
// ---------------------------------------------------------------------------
app.MapPost("/admin/rebuild", async (ReportingDbContext db, IHttpClientFactory httpFactory, IConfiguration config) =>
{
    await db.OrderReport.ExecuteDeleteAsync();
    await db.AppliedPayments.ExecuteDeleteAsync();
    await db.Customers.ExecuteDeleteAsync();

    var client = httpFactory.CreateClient();
    var results = new Dictionary<string, string>();

    foreach (var source in new[] { "Customers", "Orders", "Payments" })
    {
        var baseUrl = config[$"Sources:{source}"];
        try
        {
            var response = await client.PostAsync($"{baseUrl}/admin/republish", content: null);
            results[source] = $"{(int)response.StatusCode} {response.ReasonPhrase}";
        }
        catch (Exception ex)
        {
            results[source] = $"failed: {ex.Message}";
        }
    }

    return Results.Ok(results);
});

app.Run();
