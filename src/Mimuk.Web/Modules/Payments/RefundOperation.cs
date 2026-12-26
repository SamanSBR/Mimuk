using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Payments;

public sealed class RefundOperation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Guid DisputeId { get; set; }
    public Guid PaymentId { get; set; }
    public string ProviderIdempotencyKey { get; set; } = "";
    public string ProviderReference { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public RefundOperationStatus Status { get; set; } = RefundOperationStatus.Pending;
    public int AttemptCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? LastAttemptAtUtc { get; set; }
    public DateTimeOffset? ConfirmedAtUtc { get; set; }
}

public sealed class RefundReconciliationAudit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RefundOperationId { get; set; }
    public DateTimeOffset AttemptedAtUtc { get; set; }
    public string ProviderStatus { get; set; } = "Unknown";
    public string Outcome { get; set; } = "Pending";
    public string Detail { get; set; } = "";
}
