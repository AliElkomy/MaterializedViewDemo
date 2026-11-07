using Contracts;
using Customers.Api.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<CustomersDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("CustomersDb")));

builder.Services.AddMassTransit(x =>
{
    x.AddEntityFrameworkOutbox<CustomersDbContext>(o =>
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
    var db = scope.ServiceProvider.GetRequiredService<CustomersDbContext>();
    await db.Database.EnsureCreatedAsync();
}

app.MapPost("/customers", async (CreateCustomerRequest req, CustomersDbContext db, IPublishEndpoint publish) =>
{
    var customer = new Customer { Id = Guid.NewGuid(), Name = req.Name, Version = 1 };

    db.Customers.Add(customer);
    await publish.Publish(new CustomerRegistered(customer.Id, customer.Name, customer.Version));
    await db.SaveChangesAsync();

    return Results.Created($"/customers/{customer.Id}",
        new { id = customer.Id, name = customer.Name, version = customer.Version });
});

app.MapPut("/customers/{id:guid}/name", async (Guid id, RenameCustomerRequest req, CustomersDbContext db, IPublishEndpoint publish) =>
{
    var customer = await db.Customers.FindAsync(id);
    if (customer is null) return Results.NotFound();

    customer.Name = req.Name;
    customer.Version++;

    await publish.Publish(new CustomerRenamed(customer.Id, customer.Name, customer.Version));
    await db.SaveChangesAsync();

    return Results.Ok(new { id = customer.Id, name = customer.Name, version = customer.Version });
});

app.MapPost("/admin/republish", async (CustomersDbContext db, IPublishEndpoint publish) =>
{
    var customers = await db.Customers.AsNoTracking().ToListAsync();
    foreach (var c in customers)
        await publish.Publish(new CustomerRegistered(c.Id, c.Name, c.Version));

    await db.SaveChangesAsync();
    return Results.Ok(new { republished = customers.Count });
});

app.Run();

public record CreateCustomerRequest(string Name);
public record RenameCustomerRequest(string Name);
