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
            OrderStatus.Invalidated => "No longer available",
            _ => status.ToString()
        };

    public static string PaymentLabel(MarketplaceOrder order) =>
        order.PaymentStatus == PaymentStatus.Pending && order.Status != OrderStatus.Created
            ? "Unpaid" : order.PaymentStatus.ToString();

    public static string Label(DeliveryStatus status) => status switch
    {
        DeliveryStatus.NotStarted => "Not started",
        DeliveryStatus.AwaitingSeller => "Awaiting seller",
        DeliveryStatus.InTransit => "In transit",
        _ => status.ToString()
    };
}
