using Contracts;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Payments.Api.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PaymentsDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("PaymentsDb")));

builder.Services.AddMassTransit(x =>
{
    x.AddEntityFrameworkOutbox<PaymentsDbContext>(o =>
    {
        o.UseSqlServer();
        o.UseBusOutbox();
    });

    x.UsingRabbitMq((ctx, cfg) =>
    {
        cfg.Host(builder.Configuration["RabbitMq:Host"] ?? "localhost", "/", h =>
        {
            h.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
            h.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
        });
        cfg.ConfigureEndpoints(ctx);
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
    await db.Database.EnsureCreatedAsync();
}

app.MapPost("/payments", async (CreatePaymentRequest req, PaymentsDbContext db, IPublishEndpoint publish) =>
{
    var payment = new Payment
    {
        Id = Guid.NewGuid(),
        OrderId = req.OrderId,
        Amount = req.Amount,
        PaidAtUtc = DateTime.UtcNow
    };

    db.Payments.Add(payment);
    await publish.Publish(new PaymentReceived(payment.Id, payment.OrderId, payment.Amount, payment.PaidAtUtc));
    await db.SaveChangesAsync();

    return Results.Created($"/payments/{payment.Id}", payment);
});

app.MapPost("/admin/republish", async (PaymentsDbContext db, IPublishEndpoint publish) =>
{
    var payments = await db.Payments.AsNoTracking().ToListAsync();
    foreach (var p in payments)
        await publish.Publish(new PaymentReceived(p.Id, p.OrderId, p.Amount, p.PaidAtUtc));

    await db.SaveChangesAsync();
    return Results.Ok(new { republished = payments.Count });
});

app.Run();

public record CreatePaymentRequest(Guid OrderId, decimal Amount);
