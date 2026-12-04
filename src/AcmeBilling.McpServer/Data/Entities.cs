namespace AcmeBilling.McpServer.Data;

/// <summary>Every row that belongs to a tenant carries its id; the global query filter keys on it (AR-DATA-01).</summary>
public interface ITenantOwned
{
    string TenantId { get; set; }
}

public sealed class Customer : ITenantOwned
{
    public required string Id { get; set; }
    public string TenantId { get; set; } = "";
    public required string Name { get; set; }
    public required string Email { get; set; }

    /// <summary>Free text typed by the tenant's staff or imported from the customer. Untrusted (AR-INJ-01).</summary>
    public string? Notes { get; set; }
}

public sealed class Invoice : ITenantOwned
{
    public required string Id { get; set; }
    public string TenantId { get; set; } = "";
    public required string CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public required string Number { get; set; }
    public long AmountCents { get; set; }
    public required string Currency { get; set; }
    public DateOnly IssuedOn { get; set; }
    public DateOnly DueOn { get; set; }
    public DateOnly? PaidOn { get; set; }
}

/// <summary>A reminder the agent prepared. It is never sent by this server; a human sends it from the product UI.</summary>
public sealed class ReminderDraft : ITenantOwned
{
    public required string Id { get; set; }
    public string TenantId { get; set; } = "";
    public required string InvoiceId { get; set; }
    public required string IdempotencyKey { get; set; }
    public required string To { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }
    public required string CreatedByUserHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
