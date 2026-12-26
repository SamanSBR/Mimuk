using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Components.Shared;

public static class OrderLabels
{
    public static string Label(OrderStatus status) =>
        status switch
        {
            OrderStatus.Created => ChatView.T("Awaiting payment","در انتظار پرداخت"),
            OrderStatus.AwaitingDelivery => ChatView.T("Awaiting delivery","در انتظار تحویل"),
            OrderStatus.Delivered => ChatView.T("Awaiting buyer acceptance","در انتظار تأیید خریدار"),
            OrderStatus.Invalidated => ChatView.T("No longer available","ناموجود"),
            OrderStatus.Refunded => ChatView.T("Refunded","بازپرداخت شد"),
            _ => State(status.ToString())
        };

    public static string SettlementLabel(SellerPayoutStatus status) => status switch
    {
        SellerPayoutStatus.NotEligible => ChatView.T("Not eligible","فاقد شرایط تسویه"),
        SellerPayoutStatus.Eligible => ChatView.T("Eligible for payout","واجد شرایط تسویه"),
        _ => State(status.ToString())
    };

    public static string UtcLabel(DateTimeOffset stamp) =>
        stamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture);

    public static string PaymentLabel(MarketplaceOrder order) =>
        order.PaymentStatus == PaymentStatus.Pending && order.Status != OrderStatus.Created
            ? ChatView.T("Unpaid","پرداخت نشده") : State(order.PaymentStatus.ToString());

    public static string Label(OrderDisputeStatus status) => status switch
    {
        OrderDisputeStatus.Open => ChatView.T("Open","باز"),
        OrderDisputeStatus.RefundPending => ChatView.T("Refund being verified","در حال بررسی بازپرداخت"),
        OrderDisputeStatus.NeedsReview => ChatView.T("Needs administrator review","نیازمند بررسی مدیر"),
        OrderDisputeStatus.Refunded => ChatView.T("Refunded","بازپرداخت شد"),
        OrderDisputeStatus.Dismissed => ChatView.T("Dismissed","رد شد"),
        _ => State(status.ToString())
    };

    public static string Label(DisputeReason reason) => reason switch
    {
        DisputeReason.NotReceived => ChatView.T("Item not received","کالا دریافت نشده"),
        DisputeReason.NotAsDescribed => ChatView.T("Item not as described","کالا با توضیحات مغایرت دارد"),
        DisputeReason.Damaged => ChatView.T("Item arrived damaged","کالا آسیب‌دیده است"),
        DisputeReason.Other => ChatView.T("Other issue","مشکل دیگر"),
        _ => reason.ToString()
    };

    public static string Label(DeliveryStatus status) => status switch
    {
        DeliveryStatus.NotStarted => ChatView.T("Not started","شروع نشده"),
        DeliveryStatus.AwaitingSeller => ChatView.T("Awaiting seller","در انتظار فروشنده"),
        DeliveryStatus.InTransit => ChatView.T("In transit","در مسیر"),
        _ => State(status.ToString())
    };

    private static string State(string value) => ChatView.T(value, value switch
    {
        "Completed" => "تکمیل شد", "Cancelled" => "لغو شد", "Expired" => "منقضی شد",
        "Confirmed" => "تأیید شد", "Pending" => "در انتظار تأیید", "Failed" => "ناموفق",
        "NeedsReview" => "نیازمند بررسی", "Unknown" => "نامشخص", "Refunded" => "بازپرداخت شد",
        "Delivered" => "تحویل شد", "Accepted" => "پذیرفته شد", "Held" => "معلق",
        "Settled" => "تسویه شد", _ => value
    });
}
