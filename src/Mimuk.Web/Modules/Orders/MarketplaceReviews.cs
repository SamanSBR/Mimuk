using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Modules.Community;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Orders;

public sealed partial class MarketplaceService
{
    public Task<bool> CanReviewAsync(Guid orderId) => ReviewAsync(orderId, 0, null);
    public Task<bool> SubmitReviewAsync(Guid orderId, int stars, string body) => ReviewAsync(orderId, stars, body);

    private async Task<bool> ReviewAsync(Guid orderId, int stars, string? body)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await using var tx = await LockOrderAsync(db, orderId, default);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId && o.BuyerId == me &&
            o.AcceptedByUserId == me && o.AcceptedAtUtc != null && o.Status == OrderStatus.Completed &&
            o.PaymentStatus == PaymentStatus.Confirmed && o.DeliveryStatus == DeliveryStatus.Accepted &&
            o.DisputeStatus == DisputeStatus.None && o.DeliveredAtUtc != null &&
            db.Sellers.Any(s => s.Id == o.SellerId && s.UserId != me && o.DeliveredByUserId == s.UserId) &&
            !db.Set<Review>().Any(r => r.OrderId == orderId));
        if (order is null) return false;
        await VerifiedPaymentAsync(db, order, default);
        if (body is null) return true;
        if (stars is < 1 or > 5 || body.Trim().Length is < 1 or > 1000 || body.Contains('\0'))
            throw new DomainRuleException("Invalid review.");
        db.Add(new Review(orderId, stars, body.Trim(), time.GetUtcNow()));
        await SaveAsync(db, tx, default);
        return true;
    }
}
