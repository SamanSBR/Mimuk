using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Sellers;

public sealed partial class SellerService(MimukDbContext db, IActorContext actor)
{
    public async Task<SellerProfile> ApplyAsync(string storeName, string description, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(storeName) || storeName.Length > 120)
            throw new DomainRuleException("Store name is required and must be 120 characters or fewer.");
        var userId = await actor.GetUserIdAsync();
        if (await db.Sellers.AnyAsync(x => x.UserId == userId, cancellationToken))
            throw new DomainRuleException("This account already has a seller profile.");
        var seller = new SellerProfile { UserId = userId, StoreName = storeName.Trim(), Description = description.Trim() };
        db.Sellers.Add(seller);
        await db.SaveChangesAsync(cancellationToken);
        return seller;
    }

    public async Task<List<SellerProfile>> PendingAsync(CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        return await db.Sellers.AsNoTracking().Include(x => x.User)
            .Where(x => x.Status == SellerStatus.PendingReview).OrderBy(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task ReviewAsync(Guid sellerId, bool approve, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        var seller = await db.Sellers.SingleOrDefaultAsync(x => x.Id == sellerId, cancellationToken)
            ?? throw new KeyNotFoundException("Seller profile was not found.");
        if (seller.Status != SellerStatus.PendingReview) throw new DomainRuleException("Seller profile is not pending review.");
        seller.Status = approve ? SellerStatus.Approved : SellerStatus.Rejected;
        await db.SaveChangesAsync(cancellationToken);
    }
}
