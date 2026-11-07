using Contracts;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Orders.Api.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<OrdersDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("OrdersDb")));

builder.Services.AddMassTransit(x =>
{
    // Transactional Outbox: Publish() writes to the outbox table, a background
    // delivery service then sends the messages to RabbitMQ.
    x.AddEntityFrameworkOutbox<OrdersDbContext>(o =>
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

// Demo only: create the database + tables (including the outbox tables) on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
    await db.Database.EnsureCreatedAsync();
}

app.MapPost("/orders", async (CreateOrderRequest req, OrdersDbContext db, IPublishEndpoint publish) =>
{
    var order = new Order
    {
        Id = Guid.NewGuid(),
        CustomerId = req.CustomerId,
        Total = req.Total,
        PlacedAtUtc = DateTime.UtcNow
    };

    db.Orders.Add(order);
    await publish.Publish(new OrderPlaced(order.Id, order.CustomerId, order.Total, order.PlacedAtUtc));

    // One transaction: the order row AND the outbox message
    await db.SaveChangesAsync();

    return Results.Created($"/orders/{order.Id}", order);
});

// Used by the Reporting service's rebuild endpoint: re-emits the current state as events
app.MapPost("/admin/republish", async (OrdersDbContext db, IPublishEndpoint publish) =>
{
    var orders = await db.Orders.AsNoTracking().ToListAsync();
    foreach (var o in orders)
        await publish.Publish(new OrderPlaced(o.Id, o.CustomerId, o.Total, o.PlacedAtUtc));

    await db.SaveChangesAsync();
    return Results.Ok(new { republished = orders.Count });
});

app.Run();

public record CreateOrderRequest(Guid CustomerId, decimal Total);
