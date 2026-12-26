using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Components.Shared;

public static class OrderLabels
{
    public static string Label(OrderStatus status) =>
        status switch
        {
            OrderStatus.Created => "Awaiting payment",
            OrderStatus.AwaitingDelivery => "Awaiting delivery",
            OrderStatus.Delivered => "Awaiting buyer acceptance",
            OrderStatus.Invalidated => "No longer available",
            OrderStatus.Refunded => "Refunded",
            _ => status.ToString()
        };

    public static string SettlementLabel(SellerPayoutStatus status) => status switch
    {
        SellerPayoutStatus.NotEligible => "Not eligible",
        SellerPayoutStatus.Eligible => "Eligible for payout",
        _ => status.ToString()
    };

    public static string UtcLabel(DateTimeOffset stamp) =>
        stamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture);

    public static string PaymentLabel(MarketplaceOrder order) =>
        order.PaymentStatus == PaymentStatus.Pending && order.Status != OrderStatus.Created
            ? "Unpaid" : order.PaymentStatus.ToString();

    public static string Label(OrderDisputeStatus status) => status switch
    {
        OrderDisputeStatus.Open => "Open",
        OrderDisputeStatus.RefundPending => "Refund being verified",
        OrderDisputeStatus.NeedsReview => "Needs administrator review",
        OrderDisputeStatus.Refunded => "Refunded",
        OrderDisputeStatus.Dismissed => "Dismissed",
        _ => status.ToString()
    };

    public static string Label(DisputeReason reason) => reason switch
    {
        DisputeReason.NotReceived => "Item not received",
        DisputeReason.NotAsDescribed => "Item not as described",
        DisputeReason.Damaged => "Item arrived damaged",
        DisputeReason.Other => "Other issue",
        _ => reason.ToString()
    };

    public static string Label(DeliveryStatus status) => status switch
    {
        DeliveryStatus.NotStarted => "Not started",
        DeliveryStatus.AwaitingSeller => "Awaiting seller",
        DeliveryStatus.InTransit => "In transit",
        _ => status.ToString()
    };
}
