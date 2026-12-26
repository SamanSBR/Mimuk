using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Payments;
using Microsoft.Extensions.Options;

namespace Mimuk.Web.Modules.Orders;

public sealed partial class MarketplaceService(MimukDbContext context, IActorContext actor, IPaymentProvider paymentProvider,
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
    internal static IQueryable<Listing> AvailableListings(MimukDbContext db, Guid? ignoreUnresolvedOrderId = null) =>
        db.Listings.Where(x => x.Status == ListingStatus.Published &&
            x.Seller!.Status == SellerStatus.Approved && x.Category!.IsActive &&
            !db.Orders.Any(o => o.ListingId == x.Id &&
                (o.PaymentStatus == PaymentStatus.Confirmed || (o.Id != ignoreUnresolvedOrderId && db.Payments.Any(p => p.OrderId == o.Id &&
                    (p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Unknown || p.Status == PaymentStatus.NeedsReview))))));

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
        PaymentRecord? payment;
        var newIntent = false;
        var providerKey = $"mimuk-payment-{orderId:N}";
        await using (var db = context.CreateUnitOfWork())
        await using (var transaction = await LockOrderAsync(db, orderId, cancellationToken))
        {
            var order = await LockedPurchaseAsync(db, orderId, buyerId, cancellationToken);
            var byRequest = await db.Payments.SingleOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);
            if (byRequest is not null && byRequest.OrderId != orderId)
                throw new DomainRuleException("This idempotency key belongs to a different order.");
            payment = await db.Payments.SingleOrDefaultAsync(x => x.OrderId == orderId, cancellationToken);
            if (payment is null)
            {
                if (order.Status != OrderStatus.Created || order.PaymentStatus != PaymentStatus.Pending)
                    throw new DomainRuleException($"This order is {order.Status} and cannot be paid.");
                var listing = await AvailableListingAsync(db, order.ListingId, buyerId, cancellationToken);
                if (time.GetUtcNow() >= order.ExpiresAtUtc)
                {
                    order.CloseUnpaid(OrderStatus.Expired);
                    await SaveAsync(db, transaction, cancellationToken);
                    throw new DomainRuleException("The payment window has expired.");
                }
                if (listing is null || listing.Price != order.Total || listing.Currency != order.Currency || listing.SellerId != order.SellerId)
                {
                    order.CloseUnpaid(OrderStatus.Invalidated);
                    await SaveAsync(db, transaction, cancellationToken);
                    throw new DomainRuleException("The listing or its price changed. Review the current offer before ordering again.");
                }
                if (await db.Payments.AnyAsync(p => p.OrderId != orderId &&
                    (p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Unknown || p.Status == PaymentStatus.NeedsReview) &&
                    db.Orders.Any(o => o.Id == p.OrderId && o.ListingId == order.ListingId), cancellationToken))
                    throw new DomainRuleException("Another payment for this listing has an unresolved provider outcome.");
                payment = new PaymentRecord { OrderId = orderId, CreatedAtUtc = time.GetUtcNow(),
                    IdempotencyKey = idempotencyKey, ProviderIdempotencyKey = providerKey, ProviderReference = providerKey, Amount = order.Total,
                    Currency = order.Currency, Status = PaymentStatus.Pending };
                db.Payments.Add(payment);
                await SaveAsync(db, transaction, cancellationToken); // durable intent before provider contact
                newIntent = true;
            }
            else if (payment.Status is PaymentStatus.Confirmed or PaymentStatus.Failed or PaymentStatus.NeedsReview)
                return payment;
            else if (payment.IdempotencyKey != idempotencyKey && byRequest is not null)
                throw new DomainRuleException("This idempotency key belongs to a different payment operation.");
        }

        await BeginPaymentAttemptAsync(orderId, cancellationToken);

        ProviderOperationStatus providerStatus;
        ProviderPaymentResult providerResult;
        ProviderOperationSnapshot providerSnapshot;
        try
        {
            providerSnapshot = await paymentProvider.GetOperationAsync(providerKey, cancellationToken);
            providerStatus = providerSnapshot.Status;
            if (providerStatus == ProviderOperationStatus.Unknown && newIntent)
            {
                providerResult = await paymentProvider.ConfirmAsync(orderId, payment.Amount, payment.Currency, providerKey, cancellationToken);
                providerStatus = !providerResult.Confirmed && providerResult.Status == ProviderOperationStatus.Confirmed
                    ? ProviderOperationStatus.Rejected : providerResult.Status;
                providerSnapshot = providerStatus == ProviderOperationStatus.Pending
                    ? new(providerStatus, providerResult.Reference, orderId, payment.Amount, payment.Currency)
                    : await paymentProvider.GetOperationAsync(providerKey, cancellationToken);
                if (providerSnapshot.Status == ProviderOperationStatus.Unknown)
                    providerSnapshot = new(providerStatus, providerResult.Reference, orderId, payment.Amount, payment.Currency);
            }
            else providerResult = new(providerStatus == ProviderOperationStatus.Confirmed, providerSnapshot.Reference,
                newIntent ? "Simulated provider result." : "Recovered from provider status; unknown operations are not resubmitted.", providerStatus);
        }
        catch (Exception ex)
        {
            await SetPaymentStatusAsync(orderId, PaymentStatus.Unknown, ex.Message, cancellationToken);
            throw;
        }
        return await FinalizePaymentAsync(orderId, providerStatus, providerResult.Reference, cancellationToken, providerSnapshot);
    }

    public async Task<int> ReconcilePaymentsAsync(CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        await using var db = context.CreateUnitOfWork();
        var ids = await db.Payments.AsNoTracking().Where(p => p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Unknown)
            .OrderBy(p => p.CreatedAtUtc).Select(p => p.OrderId).Take(100).ToListAsync(cancellationToken);
        var recovered = 0;
        foreach (var id in ids)
        {
            PaymentRecord? candidate;
            ProviderOperationSnapshot snapshot;
            await using (var recoveryDb = context.CreateUnitOfWork())
            await using (var recoveryTx = await LockOrderAsync(recoveryDb, id, cancellationToken))
            {
                candidate = await recoveryDb.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.OrderId == id, cancellationToken);
                if (candidate is null || candidate.Status is not (PaymentStatus.Pending or PaymentStatus.Unknown)) continue;
                snapshot = await paymentProvider.GetOperationAsync(candidate.ProviderIdempotencyKey, cancellationToken);
            }
            if (snapshot.Status == ProviderOperationStatus.Unknown)
            {
                await WriteAuditAsync(id, snapshot.Status, "ManualReview", "Provider has no authoritative record for this operation; no new charge was submitted.", cancellationToken);
                continue;
            }
            var payment = await FinalizePaymentAsync(id, snapshot.Status, snapshot.Reference, cancellationToken, snapshot);
            if (payment.Status is PaymentStatus.Confirmed or PaymentStatus.Failed) recovered++;
        }
        return recovered;
    }

    private async Task BeginPaymentAttemptAsync(Guid id, CancellationToken token)
    {
        await using var db = context.CreateUnitOfWork();
        await using var tx = await LockOrderAsync(db, id, token);
        var payment = await db.Payments.SingleAsync(p => p.OrderId == id, token);
        payment.AttemptCount++;
        payment.LastAttemptAtUtc = time.GetUtcNow();
        db.PaymentReconciliationAudits.Add(new PaymentReconciliationAudit { PaymentId = payment.Id,
            AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = payment.Status.ToString(), Outcome = "Submitted",
            Detail = $"Provider operation {payment.ProviderIdempotencyKey} submitted; attempt {payment.AttemptCount}." });
        await SaveAsync(db, tx, token);
    }

    private async Task WriteAuditAsync(Guid id, ProviderOperationStatus state, string outcome, string detail, CancellationToken token)
    {
        await using var db = context.CreateUnitOfWork();
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.OrderId == id, token);
        db.PaymentReconciliationAudits.Add(new PaymentReconciliationAudit { PaymentId = payment.Id,
            AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = state.ToString(), Outcome = outcome,
            Detail = detail.Length > 500 ? detail[..500] : detail });
        await db.SaveChangesAsync(token);
    }

    private async Task SetPaymentStatusAsync(Guid id, PaymentStatus status, string detail, CancellationToken token)
    {
        await using var db = context.CreateUnitOfWork();
        await using var tx = await LockOrderAsync(db, id, token);
        var payment = await db.Payments.SingleAsync(p => p.OrderId == id, token);
        if (payment.Status != PaymentStatus.Confirmed) payment.Status = status;
        db.PaymentReconciliationAudits.Add(new PaymentReconciliationAudit { PaymentId = payment.Id,
            AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = "Unknown", Outcome = "ManualReview",
            Detail = detail.Length > 500 ? detail[..500] : detail });
        await SaveAsync(db, tx, token);
    }

    private async Task<PaymentRecord> FinalizePaymentAsync(Guid id, ProviderOperationStatus state, string reference,
        CancellationToken token, ProviderOperationSnapshot? providerSnapshot = null)
    {
        await using var db = context.CreateUnitOfWork();
        await using var tx = await LockOrderAsync(db, id, token);
        var order = await db.Orders.SingleAsync(o => o.Id == id, token);
        await LockListingAsync(db, order.ListingId, token);
        order = await db.Orders.SingleAsync(o => o.Id == id, token);
        var payment = await db.Payments.SingleAsync(p => p.OrderId == id, token);
        if (payment.Status == PaymentStatus.Confirmed || payment.Status == PaymentStatus.Failed)
        {
            db.PaymentReconciliationAudits.Add(new PaymentReconciliationAudit { PaymentId = payment.Id,
                AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = state.ToString(), Outcome = "AlreadyFinalized",
                Detail = "Repeated provider observation matched an already finalized payment; no financial effect was added." });
            await SaveAsync(db, tx, token);
            return payment;
        }
        if (state is ProviderOperationStatus.Unknown or ProviderOperationStatus.Pending)
        {
            payment.Status = PaymentStatus.Unknown;
            db.PaymentReconciliationAudits.Add(new PaymentReconciliationAudit { PaymentId = payment.Id,
                AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = state.ToString(), Outcome = "Unresolved",
                Detail = "Provider has not returned a final result; no replacement charge was submitted." });
            await SaveAsync(db, tx, token);
            return payment;
        }
        payment.ProviderReference = string.IsNullOrWhiteSpace(reference) ? providerSnapshot?.Reference ?? "" : reference;
        payment.ProviderAmount = providerSnapshot?.Amount;
        payment.ProviderCurrency = providerSnapshot?.Currency;
        if (state == ProviderOperationStatus.Confirmed)
        {
            var providerMatchesIntent = (providerSnapshot?.OrderId is null || providerSnapshot.OrderId == order.Id) &&
                (providerSnapshot?.Amount is null || providerSnapshot.Amount == payment.Amount) &&
                (providerSnapshot?.Currency is null || providerSnapshot.Currency == payment.Currency);
            var listing = await AvailableListingAsync(db, order.ListingId, order.BuyerId, token, order.Id);
            var valid = providerMatchesIntent && order.Status == OrderStatus.Created && time.GetUtcNow() < order.ExpiresAtUtc &&
                listing is not null && listing.Price == order.Total && listing.Currency == order.Currency && listing.SellerId == order.SellerId;
            if (valid)
            {
                payment.Status = PaymentStatus.Confirmed;
                order.ConfirmPayment();
                listing!.MarkSold();
                await OpenOrders.CloseAsync(db, order.ListingId, time.GetUtcNow(), token, order.Id);
            }
            else
            {
                payment.Status = PaymentStatus.NeedsReview;
                if (order.Status == OrderStatus.Created)
                    order.CloseUnpaid(time.GetUtcNow() >= order.ExpiresAtUtc ? OrderStatus.Expired : OrderStatus.Invalidated);
            }
            db.FinancialEvents.Add(new FinancialEvent { OrderId = order.Id, PaymentId = payment.Id,
                OccurredAtUtc = time.GetUtcNow(), EventType = FinancialEvent.PaymentConfirmed,
                Amount = providerSnapshot?.Amount ?? payment.Amount, Currency = providerSnapshot?.Currency ?? payment.Currency });
        }
        else payment.Status = PaymentStatus.Failed;
        db.PaymentReconciliationAudits.Add(new PaymentReconciliationAudit { PaymentId = payment.Id,
            AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = state.ToString(), Outcome = payment.Status.ToString(),
                Detail = payment.Status == PaymentStatus.NeedsReview
                ? (providerSnapshot is not null && ((providerSnapshot.Amount.HasValue && providerSnapshot.Amount != payment.Amount) ||
                    (!string.IsNullOrWhiteSpace(providerSnapshot.Currency) && providerSnapshot.Currency != payment.Currency) ||
                    (providerSnapshot.OrderId.HasValue && providerSnapshot.OrderId != order.Id))
                    ? "Provider amount, currency or order reference did not match the durable intent. Manual review is required."
                    : "Provider confirmed the charge after order eligibility changed. Manual refund or fulfillment review is required.")
                : "Provider state reconciled and persisted." });
        await SaveAsync(db, tx, token);
        return payment;
    }

    public async Task CancelAsync(Guid orderId, CancellationToken token = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        await using var transaction = await LockOrderAsync(db, orderId, token);
        var order = await LockedPurchaseAsync(db, orderId, buyerId, token);
        if (await db.Payments.AnyAsync(p => p.OrderId == orderId &&
            (p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Unknown), token))
            throw new DomainRuleException("Payment outcome is still being verified. This order cannot be cancelled yet.");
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

    private static Task<Listing?> AvailableListingAsync(MimukDbContext db, Guid id, Guid buyerId, CancellationToken token,
        Guid? ignoreUnresolvedOrderId = null) =>
        AvailableListings(db, ignoreUnresolvedOrderId).SingleOrDefaultAsync(x => x.Id == id && x.SellingMethod == SellingMethod.FixedPrice &&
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
            (x.PaymentStatus == PaymentStatus.Pending || x.PaymentStatus == PaymentStatus.Failed) &&
            !db.Payments.Any(p => p.OrderId == x.Id && (p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Unknown)));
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
