using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Web.Modules.Listings;

public sealed class ListingService(MimukDbContext db, IActorContext actor)
{
    public async Task<Listing> SubmitAsync(Listing listing, CancellationToken cancellationToken = default)
    {
        var userId = await actor.GetUserIdAsync();
        var seller = await db.Sellers.SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("An approved seller profile is required.");
        if (seller.Status != SellerStatus.Approved) throw new UnauthorizedAccessException("Seller account is not approved.");
        if (!await db.Categories.AnyAsync(x => x.Id == listing.CategoryId && x.IsActive, cancellationToken))
            throw new DomainRuleException("Choose an active category.");
        listing.Seller = seller;
        listing.Category = null;
        listing.SellerId = seller.Id;
        listing.SubmitForReview();
        db.Listings.Add(listing);
        await db.SaveChangesAsync(cancellationToken);
        return listing;
    }

    public async Task ReviewAsync(Guid listingId, bool approve, string? reason = null, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync();
        var listing = await db.Listings.SingleOrDefaultAsync(x => x.Id == listingId, cancellationToken)
            ?? throw new KeyNotFoundException("Listing was not found.");
        if (approve) listing.Approve(); else listing.Reject(reason ?? "");
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RequireAdministratorAsync()
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
    }
}
