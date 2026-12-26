using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Community;
using Mimuk.Web.Modules.Discovery;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Media;
using Mimuk.Web.Modules.Orders;

namespace Mimuk.Web.Modules.Sellers;

public sealed record PublicReview(int Stars, string Body, DateTimeOffset CreatedUtc);
public sealed record PublicShop(string Name, string Bio, DateTimeOffset Joined, Guid? Picture,
    List<DiscoveryCard> Listings, List<PublicReview> Reviews);

public sealed partial class SellerService
{
    private static IQueryable<Guid> Pictures(MimukDbContext data, Guid sellerId) =>
        from link in data.ListingMedia
        join listing in data.Listings on link.ListingId equals listing.Id
        where listing.SellerId == sellerId && listing.Status == ListingStatus.Published &&
              listing.Seller!.Status == SellerStatus.Approved && listing.Seller.UserId == link.Asset.OwnerId &&
              link.Asset.Status == MediaStatus.Approved
        select link.AssetId;

    public async Task SetPictureAsync(Guid? picture)
    {
        var me = await actor.GetUserIdAsync();
        await using var data = db.CreateUnitOfWork();
        var seller = await data.Sellers.SingleOrDefaultAsync(x => x.UserId == me && x.Status == SellerStatus.Approved)
            ?? throw new UnauthorizedAccessException();
        if (picture.HasValue && !await Pictures(data, seller.Id).ContainsAsync(picture.Value))
            throw new DomainRuleException("Picture unavailable.");
        seller.PictureId = picture;
        await data.SaveChangesAsync();
    }

    public async Task<PublicShop?> PublicAsync(Guid id)
    {
        await using var data = db.CreateUnitOfWork();
        var shop = await data.Sellers.Where(x => x.Id == id && x.Status == SellerStatus.Approved)
            .Select(x => new { x.StoreName, x.Description, x.CreatedAtUtc, x.PictureId }).SingleOrDefaultAsync();
        if (shop == null) return null;
        var picture = await Pictures(data, id).Where(x => x == shop.PictureId)
            .Select(x => (Guid?)x).FirstOrDefaultAsync();
        var listings = await MarketplaceService.AvailableListings(data).AsNoTracking()
            .Where(x => x.SellerId == id).OrderByDescending(x => x.PublishedAtUtc).Cards(data).ToListAsync();
        var reviews = await (from review in data.Set<Review>()
                             join order in data.Orders on review.OrderId equals order.Id
                             where order.SellerId == id && order.Status == OrderStatus.Completed &&
                                   order.PaymentStatus == PaymentStatus.Confirmed
                             orderby review.CreatedUtc descending
                             select new PublicReview(review.Stars, review.Body, review.CreatedUtc)).ToListAsync();
        return new(shop.StoreName, shop.Description, shop.CreatedAtUtc, picture, listings, reviews);
    }
}
