using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Npgsql;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    private sealed record Purchase(Guid Id, Guid BuyerId, Guid SellerUserId, Guid PaymentId,
        MarketplaceService BuyerService, MarketplaceService SellerService, ManualTime Clock);

    private static async Task<Purchase> PaidAsync(MimukDbContext db)
    {
        var clock = new ManualTime();
        var (listing, _, buyer) = await SetupOrderAsync(db, clock);
        var order = await buyer.CreateOrderAsync(listing.Id);
        var payment = await buyer.PayAsync(order.Id, "original-payment-key");
        var sellerId = listing.Seller!.UserId;
        var seller = new MarketplaceService(db, new SellerActor(sellerId), new SimulatedPaymentProvider(), clock);
        clock.Now = clock.Now.AddDays(1); // The checkout deadline no longer applies.
        return new(order.Id, order.BuyerId, sellerId, payment.Id, buyer, seller, clock);
    }

    [PostgresFact]
    public async Task Only_original_approved_seller_can_record_delivery_after_listing_transfer()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        var replacement = NewListing().Seller!;
        db.Sellers.Add(replacement);
        await db.SaveChangesAsync();
        await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.SellerId, replacement.Id));
        var other = new MarketplaceService(db, new MediaActor(replacement.UserId, true), new SimulatedPaymentProvider());
        Assert.Empty(await other.SellerOrdersAsync());
        Assert.Single(await p.SellerService.SellerOrdersAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => other.RecordDeliveryAsync(p.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => p.BuyerService.RecordDeliveryAsync(p.Id));
        await db.Sellers.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SellerStatus.Suspended));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => p.SellerService.RecordDeliveryAsync(p.Id));
        Assert.Null((await db.Orders.AsNoTracking().SingleAsync()).DeliveredAtUtc);
        await db.Sellers.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SellerStatus.Approved));
        await p.SellerService.RecordDeliveryAsync(p.Id);
        Assert.Equal(p.SellerUserId, (await db.Orders.SingleAsync()).DeliveredByUserId);
    }

    [PostgresFact]
    public async Task Only_buyer_can_accept_including_retries_after_completion()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        var other = new MarketplaceService(db, new MediaActor(Guid.NewGuid(), true), new SimulatedPaymentProvider());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => other.AcceptDeliveryAsync(p.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => p.SellerService.AcceptDeliveryAsync(p.Id));
        Assert.Single(await db.FinancialEvents.ToListAsync());
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => other.AcceptDeliveryAsync(p.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => other.RecordDeliveryAsync(p.Id));
        Assert.Equal(p.BuyerId, (await db.Orders.SingleAsync()).AcceptedByUserId);
    }

    [PostgresFact]
    public async Task Payment_cannot_be_accepted_before_delivery()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.AcceptDeliveryAsync(p.Id));
        var order = await db.Orders.SingleAsync();
        Assert.Equal(OrderStatus.AwaitingDelivery, order.Status);
        Assert.Null(order.AcceptedAtUtc);
        Assert.Equal(SellerPayoutStatus.NotEligible, order.PayoutStatus);
        Assert.Equal(FinancialEvent.PaymentConfirmed, (await db.FinancialEvents.SingleAsync()).EventType);
    }

    [PostgresFact]
    public async Task Duplicate_delivery_retains_first_audit_and_never_grants_eligibility()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        var first = p.Clock.Now;
        await Task.WhenAll(p.SellerService.RecordDeliveryAsync(p.Id), p.SellerService.RecordDeliveryAsync(p.Id));
        p.Clock.Now = first.AddHours(3);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        var row = await db.Orders.SingleAsync();
        Assert.Equal(OrderStatus.Delivered, row.Status);
        Assert.Equal(DeliveryStatus.Delivered, row.DeliveryStatus);
        Assert.Equal(first, row.DeliveredAtUtc);
        Assert.Equal(p.SellerUserId, row.DeliveredByUserId);
        Assert.Null(row.AcceptedByUserId);
        Assert.Null(row.AcceptedAtUtc);
        Assert.Equal(SellerPayoutStatus.NotEligible, row.PayoutStatus);
        Assert.Single(await db.FinancialEvents.ToListAsync());
    }

    [PostgresFact]
    public async Task Concurrent_acceptance_and_late_replays_produce_one_eligibility_event()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        var accepted = p.Clock.Now = p.Clock.Now.AddDays(2);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => p.BuyerService.AcceptDeliveryAsync(p.Id)));
        p.Clock.Now = accepted.AddDays(1);
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.CancelAsync(p.Id));
        Assert.Equal(p.PaymentId, (await p.BuyerService.PayAsync(p.Id, "replay-after-completion")).Id);
        var order = await db.Orders.SingleAsync();
        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.Equal(DeliveryStatus.Accepted, order.DeliveryStatus);
        Assert.Equal(SellerPayoutStatus.Eligible, order.PayoutStatus);
        Assert.Equal(p.BuyerId, order.AcceptedByUserId);
        Assert.Equal(accepted, order.AcceptedAtUtc);
        Assert.Equal(accepted.AddDays(-2), order.DeliveredAtUtc);
        Assert.Equal(2, await db.FinancialEvents.CountAsync());
        var grant = await db.FinancialEvents.SingleAsync(e => e.EventType == FinancialEvent.PayoutEligible);
        Assert.Equal(p.PaymentId, grant.PaymentId);
        Assert.Equal(p.Id, grant.OrderId);
        Assert.Equal(accepted, grant.OccurredAtUtc);
        Assert.Single(await db.Payments.ToListAsync());
    }

    [PostgresFact]
    public async Task Eligibility_preserves_original_price_and_currency_even_if_listing_changes()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, 700).SetProperty(x => x.Currency, "USD"));
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        var history = Assert.Single(await p.BuyerService.BuyerOrdersAsync());
        Assert.Equal(28m, history.Total);
        Assert.Equal("EUR", history.Currency);
        Assert.Equal(28m, (await db.Payments.SingleAsync()).Amount);
        Assert.Equal(2, await db.FinancialEvents.CountAsync());
        Assert.All(await db.FinancialEvents.ToListAsync(), e =>
        {
            Assert.Equal(28m, e.Amount);
            Assert.Equal("EUR", e.Currency);
            Assert.Equal(p.PaymentId, e.PaymentId);
        });
    }

    [PostgresFact]
    public async Task Delivery_write_failure_rolls_back_audit_and_allows_retry()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE marketplace_orders ADD CONSTRAINT block_delivery CHECK ("DeliveredAtUtc" IS NULL)
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => p.SellerService.RecordDeliveryAsync(p.Id));
        var order = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal(OrderStatus.AwaitingDelivery, order.Status);
        Assert.Null(order.DeliveredAtUtc);
        Assert.Null(order.DeliveredByUserId);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE marketplace_orders DROP CONSTRAINT block_delivery");
        await p.SellerService.RecordDeliveryAsync(p.Id);
        Assert.Equal(OrderStatus.Delivered, (await db.Orders.SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task Eligibility_insert_failure_rolls_back_acceptance_then_same_service_retries()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE financial_events ADD CONSTRAINT block_grant CHECK ("EventType" <> 'SellerPayoutEligible')
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => p.BuyerService.AcceptDeliveryAsync(p.Id));
        var order = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal(OrderStatus.Delivered, order.Status);
        Assert.Equal(DeliveryStatus.Delivered, order.DeliveryStatus);
        Assert.Equal(SellerPayoutStatus.NotEligible, order.PayoutStatus);
        Assert.Null(order.AcceptedAtUtc);
        Assert.Null(order.AcceptedByUserId);
        Assert.Single(await db.FinancialEvents.ToListAsync());
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE financial_events DROP CONSTRAINT block_grant");
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        Assert.Equal(SellerPayoutStatus.Eligible, (await db.Orders.SingleAsync()).PayoutStatus);
        Assert.Equal(2, await db.FinancialEvents.CountAsync());
    }

    [PostgresFact]
    public async Task Database_prevents_duplicate_confirmation_and_eligibility_events()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        foreach (var type in new[] { FinancialEvent.PaymentConfirmed, FinancialEvent.PayoutEligible })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO financial_events ("Id","OrderId","PaymentId","EventType","Amount","Currency","OccurredAtUtc")
                SELECT gen_random_uuid(),"OrderId","PaymentId","EventType","Amount","Currency","OccurredAtUtc"
                FROM financial_events WHERE "EventType" = {type}
                """));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        }
        Assert.Equal(2, await db.FinancialEvents.CountAsync());
    }

    [PostgresFact]
    public async Task Inconsistent_payment_or_confirmation_blocks_settlement()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await db.Payments.ExecuteUpdateAsync(s => s.SetProperty(x => x.Amount, 29));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.SellerService.RecordDeliveryAsync(p.Id));
        await db.Payments.ExecuteUpdateAsync(s => s.SetProperty(x => x.Amount, 28));
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await db.FinancialEvents.ExecuteUpdateAsync(s => s.SetProperty(x => x.Currency, "USD"));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.AcceptDeliveryAsync(p.Id));
        Assert.Equal(SellerPayoutStatus.NotEligible, (await db.Orders.SingleAsync()).PayoutStatus);
        Assert.Single(await db.FinancialEvents.ToListAsync());
    }

    [PostgresFact]
    public async Task Unpaid_and_closed_attempts_cannot_advance_delivery_or_settlement()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var clock = new ManualTime();
        var (listing, _, buyer) = await SetupOrderAsync(db, clock);
        var seller = new MarketplaceService(db, new SellerActor(listing.Seller!.UserId), new SimulatedPaymentProvider(), clock);
        var cancelled = await buyer.CreateOrderAsync(listing.Id);
        await buyer.CancelAsync(cancelled.Id);
        var expired = await buyer.CreateOrderAsync(listing.Id);
        clock.Now = expired.ExpiresAtUtc;
        await buyer.BuyerOrderAsync(expired.Id);
        var invalidated = await buyer.CreateOrderAsync(listing.Id);
        var open = await buyer.CreateOrderAsync(listing.Id);
        async Task Reject(Guid id)
        {
            await Assert.ThrowsAsync<DomainRuleException>(() => seller.RecordDeliveryAsync(id));
            await Assert.ThrowsAsync<DomainRuleException>(() => buyer.AcceptDeliveryAsync(id));
        }
        await Reject(open.Id);
        await buyer.PayAsync(open.Id, "winning-buyer-payment");
        await Reject(cancelled.Id);
        await Reject(expired.Id);
        await Reject(invalidated.Id);
        Assert.All(await db.Orders.ToListAsync(), x => Assert.Equal(SellerPayoutStatus.NotEligible, x.PayoutStatus));
        Assert.Single(await db.FinancialEvents.ToListAsync());
    }

    [PostgresFact]
    public async Task Held_or_disputed_order_cannot_be_made_eligible_by_acceptance()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await db.Orders.ExecuteUpdateAsync(s => s.SetProperty(x => x.DisputeStatus, DisputeStatus.Open));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.AcceptDeliveryAsync(p.Id));
        await db.Orders.ExecuteUpdateAsync(s => s.SetProperty(x => x.DisputeStatus, DisputeStatus.None)
            .SetProperty(x => x.PayoutStatus, SellerPayoutStatus.Held));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.AcceptDeliveryAsync(p.Id));
        var order = await db.Orders.SingleAsync();
        Assert.Equal(SellerPayoutStatus.Held, order.PayoutStatus);
        Assert.Equal(OrderStatus.Delivered, order.Status);
        Assert.Null(order.AcceptedAtUtc);
        Assert.Single(await db.FinancialEvents.ToListAsync());
    }

    [PostgresFact]
    public async Task Upgrade_preserves_legacy_delivery_without_fabricating_audit_or_replaying_grants()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await db.Database.MigrateAsync("20261226161338_OrderLifecycle");
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE marketplace_orders SET "Status" = 2, "DeliveryStatus" = 3;
            INSERT INTO marketplace_orders
              ("Id","ListingId","BuyerId","SellerId","Total","Currency","Status","PaymentStatus",
               "DeliveryStatus","DisputeStatus","PayoutStatus","CreatedAtUtc","ExpiresAtUtc")
            SELECT gen_random_uuid(),"ListingId","BuyerId","SellerId","Total","Currency",3,1,
                   4,0,1,"CreatedAtUtc","ExpiresAtUtc" FROM marketplace_orders
            """);
        await db.Database.MigrateAsync();
        var completed = await db.Orders.AsNoTracking().SingleAsync(x => x.Status == OrderStatus.Completed);
        await p.BuyerService.AcceptDeliveryAsync(completed.Id);
        Assert.Null((await p.BuyerService.BuyerOrderAsync(completed.Id))!.AcceptedAtUtc);
        Assert.Single(await db.FinancialEvents.ToListAsync());
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        var accepted = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Id);
        Assert.Null(accepted.DeliveredByUserId);
        Assert.Null(accepted.DeliveredAtUtc);
        Assert.Equal(p.BuyerId, accepted.AcceptedByUserId);
        Assert.Equal(1, await db.FinancialEvents.CountAsync(e => e.EventType == FinancialEvent.PayoutEligible));
    }
}
