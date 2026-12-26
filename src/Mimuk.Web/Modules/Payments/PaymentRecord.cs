using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;

namespace Mimuk.Web.Modules.Payments;

public sealed class PaymentRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public MarketplaceOrder? Order { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string ProviderIdempotencyKey { get; set; } = "";
    public string ProviderReference { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public decimal? ProviderAmount { get; set; }
    public string? ProviderCurrency { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastAttemptAtUtc { get; set; }
    public int AttemptCount { get; set; }
}

public sealed class PaymentReconciliationAudit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public DateTimeOffset AttemptedAtUtc { get; set; }
    public string ProviderStatus { get; set; } = "Unknown";
    public string Outcome { get; set; } = "Pending";
    public string Detail { get; set; } = "";
}

public sealed class FinancialEvent
{
    public const string PaymentConfirmed = "SimulatedPaymentConfirmed";
    public const string PayoutEligible = "SellerPayoutEligible";
    public const string RefundIssued = "SimulatedRefundIssued";

    public static FinancialEvent EligibilityFor(PaymentRecord payment, DateTimeOffset acceptedAt) => new()
    {
        OrderId = payment.OrderId,
        PaymentId = payment.Id,
        EventType = PayoutEligible,
        Amount = payment.Amount,
        Currency = payment.Currency,
        OccurredAtUtc = acceptedAt
    };

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Guid PaymentId { get; set; }
    public string EventType { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public DateTimeOffset OccurredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? RecordedByUserId { get; set; }
}
