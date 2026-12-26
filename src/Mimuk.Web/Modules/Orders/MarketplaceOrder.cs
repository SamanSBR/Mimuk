using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Orders;

public sealed class MarketplaceOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ListingId { get; set; }
    public Listing? Listing { get; set; }
    public Guid BuyerId { get; set; }
    public ApplicationUser? Buyer { get; set; }
    public Guid SellerId { get; set; }
    public decimal Total { get; set; }
    public string Currency { get; set; } = "EUR";
    public OrderStatus Status { get; set; } = OrderStatus.Created;
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Pending;
    public DeliveryStatus DeliveryStatus { get; private set; } = DeliveryStatus.NotStarted;
    public DisputeStatus DisputeStatus { get; set; } = DisputeStatus.None;
    public SellerPayoutStatus PayoutStatus { get; private set; } = SellerPayoutStatus.NotEligible;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAtUtc { get; set; }

    public Guid? DeliveredByUserId { get; private set; }
    public DateTimeOffset? DeliveredAtUtc { get; private set; }
    public Guid? AcceptedByUserId { get; private set; }
    public DateTimeOffset? AcceptedAtUtc { get; private set; }
    public ICollection<OrderDispute> Disputes { get; set; } = new List<OrderDispute>();

    public void CloseUnpaid(OrderStatus target)
    {
        if (target == OrderStatus.Cancelled && Status == target) return;
        if (target is not (OrderStatus.Cancelled or OrderStatus.Expired or OrderStatus.Invalidated) ||
            Status != OrderStatus.Created || PaymentStatus is not (PaymentStatus.Pending or PaymentStatus.Failed))
            throw new DomainRuleException("Only an open, unpaid order can be closed.");
        Status = target;
    }

    public void ConfirmPayment()
    {
        if (PaymentStatus == PaymentStatus.Confirmed) return;
        if (Status != OrderStatus.Created || PaymentStatus != PaymentStatus.Pending)
            throw new DomainRuleException("Payment cannot be confirmed for this order.");
        PaymentStatus = PaymentStatus.Confirmed;
        Status = OrderStatus.AwaitingDelivery;
        DeliveryStatus = DeliveryStatus.AwaitingSeller;
    }

    public void MarkDelivered(Guid sellerUserId, DateTimeOffset now)
    {
        if (Status != OrderStatus.AwaitingDelivery || PaymentStatus != PaymentStatus.Confirmed ||
            DeliveryStatus != DeliveryStatus.AwaitingSeller || PayoutStatus != SellerPayoutStatus.NotEligible ||
            DisputeStatus != DisputeStatus.None || sellerUserId == Guid.Empty || sellerUserId == BuyerId ||
            DeliveredAtUtc.HasValue || AcceptedAtUtc.HasValue || now < CreatedAtUtc)
            throw new DomainRuleException("Only a paid order awaiting delivery can be marked delivered.");
        DeliveredByUserId = sellerUserId;
        DeliveredAtUtc = now.ToUniversalTime();
        DeliveryStatus = DeliveryStatus.Delivered;
        Status = OrderStatus.Delivered;
    }

    public void AcceptDelivery(Guid buyerId, DateTimeOffset now)
    {
        if (Status != OrderStatus.Delivered || PaymentStatus != PaymentStatus.Confirmed ||
            DeliveryStatus != DeliveryStatus.Delivered || PayoutStatus != SellerPayoutStatus.NotEligible ||
            DisputeStatus != DisputeStatus.None || buyerId != BuyerId || buyerId == Guid.Empty ||
            AcceptedAtUtc.HasValue || now < (DeliveredAtUtc ?? CreatedAtUtc))
            throw new DomainRuleException("Only a delivered, undisputed order can be accepted.");
        AcceptedByUserId = buyerId;
        AcceptedAtUtc = now.ToUniversalTime();
        DeliveryStatus = DeliveryStatus.Accepted;
        Status = OrderStatus.Completed;
        PayoutStatus = SellerPayoutStatus.Eligible;
    }

    public void MarkRefunded()
    {
        if (PaymentStatus != PaymentStatus.Confirmed || Status is not (OrderStatus.AwaitingDelivery or OrderStatus.Delivered) ||
            PayoutStatus != SellerPayoutStatus.NotEligible || DisputeStatus != DisputeStatus.Open)
            throw new DomainRuleException("Only a paid, undisputed-settlement, uncompleted order can be refunded.");
        Status = OrderStatus.Refunded;
        PaymentStatus = PaymentStatus.Refunded;
        DisputeStatus = DisputeStatus.ResolvedForBuyer;
    }
}
