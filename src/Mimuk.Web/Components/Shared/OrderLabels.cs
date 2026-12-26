using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Components.Shared;

public static class OrderLabels
{
    public static string Label(OrderStatus status) =>
        status == OrderStatus.AwaitingDelivery ? "Awaiting delivery" : status.ToString();

    public static string Label(DeliveryStatus status) => status switch
    {
        DeliveryStatus.NotStarted => "Not started",
        DeliveryStatus.AwaitingSeller => "Awaiting seller",
        DeliveryStatus.InTransit => "In transit",
        _ => status.ToString()
    };
}
