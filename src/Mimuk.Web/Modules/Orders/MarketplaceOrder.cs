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
    public DeliveryStatus DeliveryStatus { get; set; } = DeliveryStatus.NotStarted;
    public DisputeStatus DisputeStatus { get; set; } = DisputeStatus.None;
    public SellerPayoutStatus PayoutStatus { get; set; } = SellerPayoutStatus.NotEligible;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public void ConfirmPayment()
    {
        if (PaymentStatus == PaymentStatus.Confirmed) return;
        if (Status != OrderStatus.Created || PaymentStatus != PaymentStatus.Pending)
            throw new DomainRuleException("Payment cannot be confirmed for this order.");
        PaymentStatus = PaymentStatus.Confirmed;
        Status = OrderStatus.AwaitingDelivery;
        DeliveryStatus = DeliveryStatus.AwaitingSeller;
    }

    public void MarkDelivered()
    {
        if (PaymentStatus != PaymentStatus.Confirmed || DeliveryStatus != DeliveryStatus.AwaitingSeller)
            throw new DomainRuleException("Only paid orders awaiting delivery can be marked delivered.");
        DeliveryStatus = DeliveryStatus.Delivered;
        Status = OrderStatus.Delivered;
    }

    public void AcceptDelivery()
    {
        if (DeliveryStatus != DeliveryStatus.Delivered || DisputeStatus != DisputeStatus.None)
            throw new DomainRuleException("Only delivered, undisputed orders can be accepted.");
        DeliveryStatus = DeliveryStatus.Accepted;
        Status = OrderStatus.Completed;
        PayoutStatus = SellerPayoutStatus.Eligible;
    }
}
