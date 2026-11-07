# Materialized View Pattern: cross-service reporting demo (.NET 8, MassTransit, RabbitMQ, EF Core)

Three source services (Orders, Customers, Payments), each with its own SQL Server database, plus a **Reporting** service that keeps a
flat, pre-joined **materialized view** (`OrderReport`) up to date by consuming events.
The report is then a single query on a single table: no cross-database joins, no calls to other services.

```
Orders API    -> OrderPlaced -----------+
Customers API -> CustomerRegistered ----+--> RabbitMQ --> Reporting API --> ReportingDb (OrderReport view)
                 CustomerRenamed -------+                 (consumers)            |
Payments API  -> PaymentReceived -------+                                 GET /reports/sales
```

## What the code demonstrates

| Concern | Where |
|---|---|
| Transactional **Outbox** (state change + event saved atomically) | `Orders.Api`, `Customers.Api`, `Payments.Api` (`AddEntityFrameworkOutbox` + `UseBusOutbox`) |
| **Idempotent** consumer (same payment never counted twice) | `Reporting.Api/Consumers/Consumers.cs` -> `PaymentReceivedConsumer` + `AppliedPayment` table |
| **Order-tolerant** consumers (payment before order, order before customer) | placeholder rows + `CustomerName = "(unknown)"` fixed later |
| **Versioned** events (ignore stale ones) | `CustomerSnapshotUpdater` (`Version`) |
| Propagating a rename into denormalized rows | `CustomerSnapshotUpdater` (`ExecuteUpdateAsync`, in one transaction) |
| Optimistic concurrency + retry | `RowVersion` on `OrderReportRow`, `UseMessageRetry` |
| **Rebuild** path | `POST /admin/rebuild` on Reporting: clears the view, sources re-publish via `/admin/republish` |

## Prerequisites

- .NET SDK 8 or newer
- Docker (for SQL Server + RabbitMQ)

## Run it

```bash
# 1) Infrastructure (SQL Server + RabbitMQ). Wait ~20 seconds for SQL Server to accept connections.
docker compose up -d

# 2) Restore + build everything
dotnet build

# 3) Start the 4 services, each in its own terminal
dotnet run --project src/Customers.Api   # http://localhost:5102
dotnet run --project src/Orders.Api      # http://localhost:5101
dotnet run --project src/Payments.Api    # http://localhost:5103
dotnet run --project src/Reporting.Api   # http://localhost:5104
```

Each service creates its own database and tables on startup (`EnsureCreated`, demo only).
RabbitMQ management UI: http://localhost:15672 (guest / guest).

Then open `requests.http` (VS Code REST Client, Visual Studio, or Rider) and run the requests top to bottom:

1. create a customer, place an order, pay it in two parts;
2. `GET /reports/sales` -> one row per customer, read from the single view table;
3. rename the customer -> the report shows the new name after a moment (eventual consistency);
4. `POST /admin/rebuild` -> the view is dropped and rebuilt from the services' current state.

If the `.sln` does not open in your IDE, recreate it:

```bash
dotnet new sln -n MaterializedViewDemo
dotnet sln add src/Contracts src/Orders.Api src/Customers.Api src/Payments.Api src/Reporting.Api
```

## Things to try (they show why the consumers are written this way)

- **Stop Reporting.Api**, create orders and payments, start it again: the queued events are processed, nothing is lost.
- **Payment before order**: post a payment with a random `orderId`, then look at `/reports/orders`: a placeholder row exists.
- **Duplicate delivery**: replay the same `PaymentReceived` (RabbitMQ UI -> publish message): `PaidAmount` does not change.

## Notes / limits of this demo

- Passwords and URLs are demo values in `appsettings.json` / `docker-compose.yml`. Use secrets in real projects.
- `EnsureCreated` is used instead of migrations to keep the demo short.
- The rebuild endpoint asks the services to re-publish their *current state*; for a production system you would also
  consider event-store replay or CDC, and pause consumers while rebuilding.
- The report is **eventually consistent**: expect a delay of milliseconds to seconds.
- Package versions float (`8.*`) so the sample restores the latest MassTransit 8.x. Pin exact versions when you adopt it.
  (MassTransit v9 is a commercial product, so the project stays on v8.)
