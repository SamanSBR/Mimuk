using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Media;

namespace Mimuk.Web.Modules.Orders;

public sealed class MarketplaceService(MimukDbContext db, IActorContext actor, IPaymentProvider paymentProvider)
{
    public Task<List<Listing>> BrowseListingsAsync(string? query = null, string? categorySlug = null, CancellationToken cancellationToken = default)
    {
        var listings = db.Listings.AsNoTracking().Include(x => x.Seller).Include(x => x.Category)
            .Where(x => x.Status == ListingStatus.Published && x.Seller!.Status == SellerStatus.Approved && x.Category!.IsActive);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            listings = listings.Where(x => x.Title.Contains(term) || x.Description.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(categorySlug)) listings = listings.Where(x => x.Category!.Slug == categorySlug);
        return listings.OrderByDescending(x => x.CreatedAtUtc).Take(24).ToListAsync(cancellationToken);
    }

    public Task<Listing?> GetListingAsync(Guid listingId, CancellationToken cancellationToken = default) =>
        db.Listings.AsNoTracking().Include(x => x.Seller)
            .SingleOrDefaultAsync(x => x.Id == listingId && x.Status == ListingStatus.Published && x.Seller!.Status == SellerStatus.Approved && x.Category!.IsActive, cancellationToken);

    public async Task<MarketplaceOrder> CreateOrderAsync(Guid listingId, CancellationToken cancellationToken = default)
    {
        return await CreateOrderAsync(listingId, Guid.NewGuid(), cancellationToken);
    }

    public async Task<MarketplaceOrder> CreateOrderAsync(Guid listingId, Guid attemptId, CancellationToken cancellationToken = default)
    {
        if (attemptId == Guid.Empty) throw new DomainRuleException("A checkout attempt ID is required.");
        var buyerId = await actor.GetUserIdAsync();
        await using var transaction = await LockOrderAsync(attemptId, cancellationToken);
        var prior = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId, cancellationToken);
        if (prior is not null)
        {
            if (prior.BuyerId != buyerId || prior.ListingId != listingId)
                throw new DomainRuleException("This checkout attempt belongs to another purchase.");
            return prior;
        }
        var listing = await db.Listings.AsNoTracking().Include(x => x.Seller).Include(x => x.Category)
            .SingleOrDefaultAsync(x => x.Id == listingId, cancellationToken)
            ?? throw new KeyNotFoundException("Listing was not found.");
        if (listing.Status != ListingStatus.Published || listing.SellingMethod != SellingMethod.FixedPrice ||
            listing.Seller?.Status != SellerStatus.Approved || listing.Category?.IsActive != true)
            throw new DomainRuleException("This listing is not available for fixed-price purchase.");
        if (listing.Seller.UserId == buyerId) throw new DomainRuleException("A seller cannot buy their own listing.");

        var order = new MarketplaceOrder
        {
            Id = attemptId,
            ListingId = listing.Id,
            BuyerId = buyerId,
            SellerId = listing.SellerId,
            Total = listing.Price,
            Currency = listing.Currency
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return order;
    }

    public async Task<PaymentRecord> PayAsync(Guid orderId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (idempotencyKey.Length is < 16 or > 128)
            throw new DomainRuleException("Payment idempotency key must be between 16 and 128 characters.");

        await using var transaction = await LockOrderAsync(orderId, cancellationToken);
        var order = await db.Orders.SingleOrDefaultAsync(x => x.Id == orderId, cancellationToken)
            ?? throw new KeyNotFoundException("Order was not found.");
        // A Blazor circuit can retain an entity across requests made from other tabs.
        if (transaction is not null) await db.Entry(order).ReloadAsync(cancellationToken);
        if (transaction is not null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(3, hashtext({order.ListingId.ToString()}))", cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(2, hashtext({idempotencyKey}))", cancellationToken);
        }
        if (order.BuyerId != await actor.GetUserIdAsync()) throw new UnauthorizedAccessException("Only the buyer can pay this order.");

        var priorKey = await db.Payments.Include(x => x.Order)
            .SingleOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);
        if (priorKey is not null)
        {
            if (priorKey.OrderId != orderId) throw new DomainRuleException("This idempotency key belongs to a different order.");
            return priorKey;
        }

        var existing = await db.Payments.SingleOrDefaultAsync(x => x.OrderId == orderId && x.Status == PaymentStatus.Confirmed, cancellationToken);
        if (existing is not null) return existing;
        if (order.Status != OrderStatus.Created || order.PaymentStatus != PaymentStatus.Pending)
            throw new DomainRuleException("Order is not awaiting payment.");

        var listing = await db.Listings.SingleOrDefaultAsync(x => x.Id == order.ListingId, cancellationToken)
            ?? throw new KeyNotFoundException("Listing was not found.");
        if (transaction is not null) await db.Entry(listing).ReloadAsync(cancellationToken);
        if (listing.Status != ListingStatus.Published)
            throw new DomainRuleException("This listing is no longer available for purchase.");

        var providerResult = await paymentProvider.ConfirmAsync(order.Id, order.Total, order.Currency, idempotencyKey, cancellationToken);
        var payment = new PaymentRecord
        {
            OrderId = order.Id,
            IdempotencyKey = idempotencyKey,
            ProviderReference = providerResult.Reference,
            Amount = order.Total,
            Currency = order.Currency,
            Status = providerResult.Confirmed ? PaymentStatus.Confirmed : PaymentStatus.Failed
        };
        db.Payments.Add(payment);
        if (providerResult.Confirmed)
        {
            order.ConfirmPayment();
            listing.MarkSold();
            db.FinancialEvents.Add(new FinancialEvent
            {
                OrderId = order.Id,
                PaymentId = payment.Id,
                EventType = "SimulatedPaymentConfirmed",
                Amount = order.Total,
                Currency = order.Currency
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return payment;
    }

    // Serialize the read/check/write sequence across circuits. Separate lock namespaces
    // keep the order-before-payment-key acquisition order consistent.
    private async Task<IDbContextTransaction?> LockOrderAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return null;
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(1, hashtext({id.ToString()}))", cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public async Task<List<MarketplaceOrder>> BuyerOrdersAsync(CancellationToken cancellationToken = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        return await db.Orders.AsNoTracking().Include(x => x.Listing).Where(x => x.BuyerId == buyerId)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task<List<MarketplaceOrder>> SellerOrdersAsync(CancellationToken cancellationToken = default)
    {
        var sellerUserId = await actor.GetUserIdAsync();
        return await db.Orders.AsNoTracking().Include(x => x.Listing)
            .Where(x => x.Listing != null && x.Listing.Seller != null && x.Listing.Seller.UserId == sellerUserId)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task<List<MarketplaceOrder>> AdminOrdersAsync(CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        return await db.Orders.AsNoTracking().Include(x => x.Listing)
            .OrderByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
    }
}
