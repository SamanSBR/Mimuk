using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Orders;

internal static class OpenOrders
{
    // Called inside the listing transaction. Never acquire individual competitor
    // advisory locks here: another buyer may hold one while waiting for this listing.
    public static async Task CloseAsync(MimukDbContext db, Guid listingId, DateTimeOffset now,
        CancellationToken token, Guid? winner = null)
    {
        var open = db.Orders.Where(x => x.ListingId == listingId && x.Id != winner &&
            x.Status == OrderStatus.Created && (x.PaymentStatus == PaymentStatus.Pending || x.PaymentStatus == PaymentStatus.Failed));
        if (db.Database.IsNpgsql())
        {
            await open.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status,
                x => x.ExpiresAtUtc <= now ? OrderStatus.Expired : OrderStatus.Invalidated), token);
            return;
        }

        foreach (var order in await open.ToListAsync(token))
            order.CloseUnpaid(order.ExpiresAtUtc <= now ? OrderStatus.Expired : OrderStatus.Invalidated);
    }
}
