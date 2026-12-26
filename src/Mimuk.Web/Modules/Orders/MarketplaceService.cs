using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Payments;
using Microsoft.Extensions.Options;

namespace Mimuk.Web.Modules.Orders;

public sealed class MarketplaceService(MimukDbContext context, IActorContext actor, IPaymentProvider paymentProvider,
    TimeProvider? clock = null, IOptions<OrderOptions>? options = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly OrderOptions settings = options?.Value ?? new();

    public Task<List<Listing>> BrowseListingsAsync(string? query = null, string? categorySlug = null, CancellationToken cancellationToken = default)
    {
        var listings = AvailableListings(context).Include(x => x.Seller).Include(x => x.Category).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            listings = listings.Where(x => x.Title.Contains(term) || x.Description.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(categorySlug)) listings = listings.Where(x => x.Category!.Slug == categorySlug);
        return listings.OrderByDescending(x => x.CreatedAtUtc).Take(24).ToListAsync(cancellationToken);
    }

    public Task<Listing?> GetListingAsync(Guid listingId, CancellationToken cancellationToken = default) =>
        AvailableListings(context).AsNoTracking().Include(x => x.Seller)
            .SingleOrDefaultAsync(x => x.Id == listingId, cancellationToken);

    // Some historical demo listings remained published after a confirmed purchase.
    private static IQueryable<Listing> AvailableListings(MimukDbContext db) =>
        db.Listings.Where(x => x.Status == ListingStatus.Published &&
            x.Seller!.Status == SellerStatus.Approved && x.Category!.IsActive &&
            !db.Orders.Any(o => o.ListingId == x.Id && o.PaymentStatus == PaymentStatus.Confirmed));

    public async Task<MarketplaceOrder> CreateOrderAsync(Guid listingId, CancellationToken cancellationToken = default)
    {
        return await CreateOrderAsync(listingId, Guid.NewGuid(), cancellationToken);
    }

    public async Task<MarketplaceOrder> CreateOrderAsync(Guid listingId, Guid attemptId, CancellationToken cancellationToken = default)
    {
        if (attemptId == Guid.Empty) throw new DomainRuleException("A checkout attempt ID is required.");
        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await using var transaction = await LockOrderAsync(db, attemptId, cancellationToken);
        await LockListingAsync(db, listingId, cancellationToken);
        var prior = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId, cancellationToken);
        if (prior is not null)
        {
            if (prior.BuyerId != buyerId || prior.ListingId != listingId)
                throw new DomainRuleException("This checkout attempt belongs to another purchase.");
            await ExpireAsync(db, buyerId, attemptId, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return await db.Orders.AsNoTracking().SingleAsync(x => x.Id == attemptId, cancellationToken);
        }
        var listing = await AvailableListingAsync(db, listingId, buyerId, cancellationToken)
            ?? throw new DomainRuleException("This listing is no longer available for fixed-price purchase.");

        var now = time.GetUtcNow();
        var order = new MarketplaceOrder
        {
            Id = attemptId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(settings.ExpirationMinutes),
            ListingId = listing.Id,
            BuyerId = buyerId,
            SellerId = listing.SellerId,
            Total = listing.Price,
            Currency = listing.Currency
        };
        db.Orders.Add(order);
        await SaveAsync(db, transaction, cancellationToken);
        return order;
    }

    public async Task<PaymentRecord> PayAsync(Guid orderId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (idempotencyKey.Length is < 16 or > 128)
            throw new DomainRuleException("Payment idempotency key must be between 16 and 128 characters.");

        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await using var transaction = await LockOrderAsync(db, orderId, cancellationToken);
        var order = await LockedPurchaseAsync(db, orderId, buyerId, cancellationToken);
        if (transaction is not null)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(2, hashtext({idempotencyKey}))", cancellationToken);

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
            throw new DomainRuleException($"This order is {order.Status} and cannot be paid.");

        async Task RejectAsync(OrderStatus status, string message)
        {
            order.CloseUnpaid(status);
            await SaveAsync(db, transaction, cancellationToken);
            throw new DomainRuleException(message);
        }

        var listing = await AvailableListingAsync(db, order.ListingId, buyerId, cancellationToken);
        if (time.GetUtcNow() >= order.ExpiresAtUtc)
            await RejectAsync(OrderStatus.Expired, "The payment window has expired.");
        if (listing is null || listing.Price != order.Total || listing.Currency != order.Currency || listing.SellerId != order.SellerId)
            await RejectAsync(OrderStatus.Invalidated, "The listing or its price changed. Review the current offer before ordering again.");

        var providerResult = await paymentProvider.ConfirmAsync(order.Id, order.Total, order.Currency, idempotencyKey, cancellationToken);
        var confirmedAt = time.GetUtcNow();
        if (confirmedAt >= order.ExpiresAtUtc)
            await RejectAsync(OrderStatus.Expired, "The payment window expired before confirmation.");
        var payment = new PaymentRecord
        {
            OrderId = order.Id,
            CreatedAtUtc = confirmedAt,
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
            listing!.MarkSold();
            await OpenOrders.CloseAsync(db, order.ListingId, confirmedAt, cancellationToken, order.Id);
            db.FinancialEvents.Add(new FinancialEvent
            {
                OrderId = order.Id,
                PaymentId = payment.Id,
                OccurredAtUtc = confirmedAt,
                EventType = FinancialEvent.PaymentConfirmed,
                Amount = order.Total,
                Currency = order.Currency
            });
        }
        await SaveAsync(db, transaction, cancellationToken);
        return payment;
    }

    public async Task CancelAsync(Guid orderId, CancellationToken token = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await using var transaction = await LockOrderAsync(db, orderId, token);
        var order = await LockedPurchaseAsync(db, orderId, buyerId, token);
        if (order.Status == OrderStatus.Created && time.GetUtcNow() >= order.ExpiresAtUtc)
        {
            order.CloseUnpaid(OrderStatus.Expired);
            await SaveAsync(db, transaction, token);
            throw new DomainRuleException("This order has already expired.");
        }
        order.CloseUnpaid(OrderStatus.Cancelled);
        await SaveAsync(db, transaction, token);
    }

    public Task RecordDeliveryAsync(Guid orderId, CancellationToken token = default) =>
        AdvanceDeliveryAsync(orderId, accept: false, token);

    public Task AcceptDeliveryAsync(Guid orderId, CancellationToken token = default) =>
        AdvanceDeliveryAsync(orderId, accept: true, token);

    private async Task AdvanceDeliveryAsync(Guid orderId, bool accept, CancellationToken token)
    {
        var userId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await using var transaction = await LockOrderAsync(db, orderId, token);
        var owned = accept
            ? db.Orders.Where(o => o.BuyerId == userId)
            : db.Orders.Where(o => o.BuyerId != userId && db.Sellers.Any(s =>
                s.Id == o.SellerId && s.UserId == userId && s.Status == SellerStatus.Approved));
        var order = await owned.SingleOrDefaultAsync(o => o.Id == orderId, token)
            ?? throw new UnauthorizedAccessException("Order unavailable.");

        // Authorize even retries. An old delivery request must never undo acceptance.
        if (order.Status == OrderStatus.Completed && order.DeliveryStatus == DeliveryStatus.Accepted) return;
        if (!accept && order.Status == OrderStatus.Delivered && order.DeliveryStatus == DeliveryStatus.Delivered) return;

        if (order.PaymentStatus != PaymentStatus.Confirmed)
            throw new DomainRuleException("Payment must be confirmed before delivery.");
        var payment = await VerifiedPaymentAsync(db, order, token);
        var now = time.GetUtcNow();
        if (now < payment.CreatedAtUtc)
            throw new DomainRuleException("Delivery cannot precede payment.");
        if (accept)
        {
            order.AcceptDelivery(userId, now);
            db.FinancialEvents.Add(FinancialEvent.EligibilityFor(payment, now));
        }
        else
        {
            order.MarkDelivered(userId, now);
        }
        await SaveAsync(db, transaction, token);
    }

    private static async Task<PaymentRecord> VerifiedPaymentAsync(MimukDbContext db, MarketplaceOrder order, CancellationToken token)
    {
        // A status flag alone is insufficient. Reconcile the original purchase,
        // confirmed payment and financial event without consulting today's listing.
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.OrderId == order.Id && p.Status == PaymentStatus.Confirmed)
            .Take(2).ToListAsync(token);
        if (payments.Count == 1)
        {
            var payment = payments[0];
            if (payment.Amount > 0 && payment.Amount == order.Total && payment.Currency == order.Currency &&
                await db.FinancialEvents.AnyAsync(e => e.OrderId == order.Id && e.PaymentId == payment.Id &&
                    e.EventType == FinancialEvent.PaymentConfirmed && e.Amount == payment.Amount &&
                    e.Currency == payment.Currency, token))
                return payment;
        }
        throw new DomainRuleException("The payment records do not match. This order needs review.");
    }

    private static async Task SaveAsync(MimukDbContext db, IDbContextTransaction? transaction, CancellationToken token)
    {
        await db.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
    }

    private static async Task<MarketplaceOrder> LockedPurchaseAsync(MimukDbContext db, Guid id, Guid buyerId, CancellationToken token)
    {
        var listingId = await db.Orders.Where(x => x.Id == id && x.BuyerId == buyerId)
            .Select(x => (Guid?)x.ListingId).SingleOrDefaultAsync(token)
            ?? throw new UnauthorizedAccessException("Order unavailable.");
        await LockListingAsync(db, listingId, token);
        // A competing purchase can invalidate this order while we wait.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""SELECT "Id" FROM marketplace_orders WHERE "Id" = {id} FOR UPDATE""", token);
        return await db.Orders.SingleAsync(x => x.Id == id && x.BuyerId == buyerId, token);
    }

    private static async Task LockListingAsync(MimukDbContext db, Guid listingId, CancellationToken token)
    {
        if (!db.Database.IsNpgsql()) return;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(3, hashtext({listingId.ToString()}))", token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT l."Id" FROM listings l
            JOIN seller_profiles s ON s."Id" = l."SellerId"
            JOIN catalog_categories c ON c."Id" = l."CategoryId"
            WHERE l."Id" = {listingId} FOR UPDATE OF l FOR SHARE OF s, c
            """, token);
    }

    private static Task<Listing?> AvailableListingAsync(MimukDbContext db, Guid id, Guid buyerId, CancellationToken token) =>
        AvailableListings(db).SingleOrDefaultAsync(x => x.Id == id && x.SellingMethod == SellingMethod.FixedPrice &&
            x.Price > 0 && x.Seller!.UserId != buyerId, token);

    // Serialize the read/check/write sequence across circuits. Separate lock namespaces
    // keep the order-before-payment-key acquisition order consistent.
    private static async Task<IDbContextTransaction?> LockOrderAsync(MimukDbContext db, Guid id, CancellationToken cancellationToken)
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

    private async Task ExpireAsync(MimukDbContext db, Guid buyerId, Guid id, CancellationToken token)
    {
        var now = time.GetUtcNow();
        var due = db.Orders.Where(x => x.BuyerId == buyerId && x.Id == id &&
            x.Status == OrderStatus.Created && x.ExpiresAtUtc <= now &&
            (x.PaymentStatus == PaymentStatus.Pending || x.PaymentStatus == PaymentStatus.Failed));
        if (db.Database.IsNpgsql())
            await due.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, OrderStatus.Expired), token);
        else
        {
            foreach (var order in await due.ToListAsync(token)) order.CloseUnpaid(OrderStatus.Expired);
            await db.SaveChangesAsync(token);
        }
    }

    public async Task<MarketplaceOrder?> BuyerOrderAsync(Guid id, CancellationToken token = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await ExpireAsync(db, buyerId, id, token);
        return await db.Orders.AsNoTracking().Include(x => x.Listing)
            .SingleOrDefaultAsync(x => x.Id == id && x.BuyerId == buyerId, token);
    }

    public async Task<List<MarketplaceOrder>> BuyerOrdersAsync(CancellationToken cancellationToken = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await HistoryAsync(db.Orders.Where(x => x.BuyerId == buyerId), cancellationToken);
    }

    public async Task<List<MarketplaceOrder>> SellerOrdersAsync(CancellationToken cancellationToken = default)
    {
        var sellerUserId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        var orders = db.Orders.Where(x => db.Sellers.Any(s => s.Id == x.SellerId && s.UserId == sellerUserId));
        return await HistoryAsync(orders, cancellationToken);
    }

    public async Task<List<MarketplaceOrder>> AdminOrdersAsync(CancellationToken cancellationToken = default, int? limit = null)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        return await HistoryAsync(context.Orders, cancellationToken, limit);
    }

    private async Task<List<MarketplaceOrder>> HistoryAsync(IQueryable<MarketplaceOrder> orders,
        CancellationToken token, int? limit = null)
    {
        var sorted = orders.AsNoTracking().Include(x => x.Listing).OrderByDescending(x => x.CreatedAtUtc);
        var rows = await (limit.HasValue ? sorted.Take(limit.Value) : sorted).ToListAsync(token);
        // Show effective status without locking multiple buyers or listings on a dashboard read.
        var now = time.GetUtcNow();
        foreach (var row in rows)
            if (row.Status == OrderStatus.Created && row.ExpiresAtUtc <= now &&
                row.PaymentStatus is PaymentStatus.Pending or PaymentStatus.Failed)
                row.CloseUnpaid(OrderStatus.Expired);
        return rows;
    }
}
