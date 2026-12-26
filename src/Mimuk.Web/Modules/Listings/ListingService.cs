using Mimuk.Web.Modules.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Web.Modules.Listings;

public sealed class ListingService(MimukDbContext db, IActorContext actor, TimeProvider? clock = null)
{
    private static void ValidateDraft(Listing item)
    {
        if (string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 180 || item.Description.Length > 5000 ||
            item.Condition.Length > 120 || item.Price is < 0 or > 10000000 || decimal.Round(item.Price, 2) != item.Price)
            throw new DomainRuleException("Check title, description, condition and EUR price (up to two decimals).");
    }

    public async Task<Listing> SaveDraftAsync(Listing listing, CancellationToken cancellationToken = default)
    {
        var seller = await RequireApprovedSellerAsync(cancellationToken);
        if (!await db.Categories.AnyAsync(x => x.Id == listing.CategoryId && x.IsActive, cancellationToken))
            throw new DomainRuleException("Choose an active category.");
        ValidateDraft(listing);
        listing.Seller = seller;
        listing.Category = null;
        listing.SellerId = seller.Id;
        listing.Status = ListingStatus.Draft;
        db.Listings.Add(listing);
        await db.SaveChangesAsync(cancellationToken);
        return listing;
    }

    public async Task<Listing> SubmitAsync(Listing listing, CancellationToken cancellationToken = default)
    {
        var seller = await RequireApprovedSellerAsync(cancellationToken);
        if (!await db.Categories.AnyAsync(x => x.Id == listing.CategoryId && x.IsActive, cancellationToken))
            throw new DomainRuleException("Choose an active category.");
        ValidateDraft(listing);
        listing.Seller = seller;
        listing.Category = null;
        listing.SellerId = seller.Id;
        listing.SubmitForReview();
        db.Listings.Add(listing);
        await db.SaveChangesAsync(cancellationToken);
        return listing;
    }

    public async Task UpdateAsync(Guid listingId, string title, string description, string condition, decimal price, Guid categoryId, bool submit, CancellationToken cancellationToken = default)
    {
        await using var transaction = await LockListingAsync(listingId, cancellationToken);
        var listing = await OwnedListingAsync(listingId, cancellationToken);
        if (!await db.Categories.AnyAsync(x => x.Id == categoryId && x.IsActive, cancellationToken))
            throw new DomainRuleException("Choose an active category.");
        ValidateDraft(new Listing { Title = title, Description = description, Condition = condition, Price = price });
        if (!submit && listing.Status == ListingStatus.Draft)
        {
            listing.Title = title.Trim();
            listing.Description = description.Trim();
            listing.Condition = condition.Trim();
            listing.Price = price;
            listing.CategoryId = categoryId;
        }
        else
        {
            if (!submit) throw new DomainRuleException("Only a draft can be saved without review.");
            listing.UpdateDetails(title, description, condition, price, categoryId);
        }
        if (submit && listing.Status != ListingStatus.PendingReview) listing.SubmitForReview();
        await OpenOrders.CloseAsync(db, listingId, (clock ?? TimeProvider.System).GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ManageAsync(Guid listingId, string action, CancellationToken cancellationToken = default)
    {
        await using var transaction = await LockListingAsync(listingId, cancellationToken);
        var listing = await OwnedListingAsync(listingId, cancellationToken);
        switch (action)
        {
            case "submit":
                ValidateDraft(listing);
                if (string.IsNullOrWhiteSpace(listing.Condition) ||
                    !await db.Categories.AnyAsync(x => x.Id == listing.CategoryId && x.IsActive, cancellationToken))
                    throw new DomainRuleException("Choose an active category and enter the condition.");
                listing.SubmitForReview();
                break;
            case "reserve": listing.Reserve(); break;
            case "release": listing.ReleaseReservation(); break;
            case "archive": listing.Archive(); break;
            case "sold": listing.MarkSold(); break;
            default: throw new DomainRuleException("Unknown listing action.");
        }
        await OpenOrders.CloseAsync(db, listingId, (clock ?? TimeProvider.System).GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task<Listing> OwnedListingAsync(Guid listingId, CancellationToken cancellationToken)
    {
        var userId = await actor.GetUserIdAsync();
        var listing = await db.Listings.SingleOrDefaultAsync(x => x.Id == listingId && x.Seller!.UserId == userId && x.Seller.Status == SellerStatus.Approved, cancellationToken)
            ?? throw new KeyNotFoundException("Listing was not found.");
        if (db.Database.IsNpgsql()) await db.Entry(listing).ReloadAsync(cancellationToken);
        if (!await db.Sellers.AnyAsync(x => x.Id == listing.SellerId && x.UserId == userId && x.Status == SellerStatus.Approved, cancellationToken))
            throw new UnauthorizedAccessException("Seller account is not approved.");
        return listing;
    }

    private async Task<IDbContextTransaction?> LockListingAsync(Guid listingId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return null;
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(3, hashtext({listingId.ToString()}))", cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private async Task<SellerProfile> RequireApprovedSellerAsync(CancellationToken cancellationToken)
    {
        var userId = await actor.GetUserIdAsync();
        var seller = await db.Sellers.SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken)
            ?? throw new UnauthorizedAccessException("An approved seller profile is required.");
        if (seller.Status != SellerStatus.Approved) throw new UnauthorizedAccessException("Seller account is not approved.");
        return seller;
    }

    public async Task ReviewAsync(Guid listingId, bool approve, string? reason = null, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync();
        await using var transaction = await LockListingAsync(listingId, cancellationToken);
        var listing = await db.Listings.SingleOrDefaultAsync(x => x.Id == listingId, cancellationToken)
            ?? throw new KeyNotFoundException("Listing was not found.");
        if (transaction is not null) await db.Entry(listing).ReloadAsync(cancellationToken);
        if (approve) listing.Approve(); else listing.Reject(reason ?? "");
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task RequireAdministratorAsync()
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
    }
}
