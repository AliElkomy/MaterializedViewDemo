namespace Contracts;

// Integration events shared between the services.
// Rule of thumb: adding fields is safe; removing or renaming fields breaks consumers.

public record OrderPlaced(Guid OrderId, Guid CustomerId, decimal Total, DateTime PlacedAtUtc);

public record CustomerRegistered(Guid CustomerId, string Name, long Version);

public record CustomerRenamed(Guid CustomerId, string Name, long Version);

public record PaymentReceived(Guid PaymentId, Guid OrderId, decimal Amount, DateTime PaidAtUtc);
