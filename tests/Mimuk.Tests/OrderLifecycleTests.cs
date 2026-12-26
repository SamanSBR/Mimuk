using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2030-01-01T10:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class SlowConfirmation(ManualTime clock) : IPaymentProvider
    {
        public Task<ProviderPaymentResult> ConfirmAsync(Guid id, decimal amount, string currency, string key, CancellationToken token)
        {
            clock.Now = clock.Now.AddMinutes(15);
            return Task.FromResult(new ProviderPaymentResult(true, "late", "test"));
        }
    }

    private static async Task<(Listing Listing, Buyer Owner, MarketplaceService Market)> SetupOrderAsync(
        MimukDbContext db, TimeProvider? clock = null, IPaymentProvider? provider = null)
    {
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var actor = new Buyer(buyer.Id);
        return (listing, actor, new MarketplaceService(db, actor, provider ?? new SimulatedPaymentProvider(), clock));
    }

    [PostgresFact]
    public async Task Only_owner_can_view_or_cancel_and_duplicate_cancellation_is_safe()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (listing, _, market) = await SetupOrderAsync(db);
        var order = await market.CreateOrderAsync(listing.Id);
        var stranger = new MarketplaceService(db, new Buyer(Guid.NewGuid()), new SimulatedPaymentProvider());
        Assert.Null(await stranger.BuyerOrderAsync(order.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.CancelAsync(order.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.PayAsync(order.Id, "unauthorized-payment"));
        Assert.Equal(OrderStatus.Created, (await market.BuyerOrderAsync(order.Id))!.Status);
        await Task.WhenAll(market.CancelAsync(order.Id), market.CancelAsync(order.Id));
        Assert.Equal(OrderStatus.Cancelled, (await market.CreateOrderAsync(listing.Id, order.Id)).Status);
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(order.Id, "cancelled-payment"));
        Assert.Empty(await db.Payments.ToListAsync());
        Assert.Equal(ListingStatus.Published, (await db.Listings.AsNoTracking().SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task Cancellation_and_payment_have_exactly_one_winner()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (listing, _, market) = await SetupOrderAsync(db);
        var order = await market.CreateOrderAsync(listing.Id);
        var results = await Task.WhenAll(Capture(() => market.CancelAsync(order.Id)),
            Capture(() => market.PayAsync(order.Id, "race-cancellation")));
        Assert.Single(results, x => x is null);
        Assert.Single(results, x => x is DomainRuleException);
        var paid = results[1] is null;
        Assert.Equal(paid ? OrderStatus.AwaitingDelivery : OrderStatus.Cancelled, (await db.Orders.SingleAsync()).Status);
        Assert.Equal(paid ? ListingStatus.Sold : ListingStatus.Published, (await db.Listings.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(paid ? 1 : 0, await db.Payments.CountAsync());
        Assert.Equal(paid ? 1 : 0, await db.FinancialEvents.CountAsync());
    }

    [PostgresFact]
    public async Task Confirmed_payment_survives_deadline_and_cannot_be_cancelled()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var clock = new ManualTime();
        var (listing, _, market) = await SetupOrderAsync(db, clock);
        var order = await market.CreateOrderAsync(listing.Id);
        clock.Now = order.ExpiresAtUtc.AddMilliseconds(-1);
        var paid = await market.PayAsync(order.Id, "confirm-before-deadline");
        clock.Now = order.ExpiresAtUtc;
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CancelAsync(order.Id));
        Assert.Equal(paid.Id, (await market.PayAsync(order.Id, "confirm-before-deadline")).Id);
        Assert.Single(await db.FinancialEvents.ToListAsync());
    }

    [PostgresFact]
    public async Task Deadline_is_persisted_and_enforced_after_host_restart_and_configuration_change()
    {
        var clock = new ManualTime();
        Guid id;
        Buyer actor;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
            var (listing, owner, _) = await SetupOrderAsync(db, clock);
            actor = owner;
            var market = new MarketplaceService(db, owner, new SimulatedPaymentProvider(), clock,
                Options.Create(new OrderOptions { ExpirationMinutes = 3 }));
            id = (await market.CreateOrderAsync(listing.Id)).Id;
        }
        await app.DisposeAsync();
        app = BuildApp("Development", new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MIMUK_TEST_POSTGRES"))
            { SearchPath = schema, Pooling = false }.ConnectionString);
        await using var restarted = app.Services.CreateAsyncScope();
        var fresh = restarted.ServiceProvider.GetRequiredService<MimukDbContext>();
        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal(clock.Now, (await fresh.Orders.AsNoTracking().SingleAsync()).ExpiresAtUtc);
        var checkout = new MarketplaceService(fresh, actor, new ThrowingProvider(), clock);
        await Assert.ThrowsAsync<DomainRuleException>(() => checkout.PayAsync(id, "already-expired-order"));
        Assert.Equal(OrderStatus.Expired, (await fresh.Orders.SingleAsync()).Status);
        await Assert.ThrowsAsync<DomainRuleException>(() => checkout.CancelAsync(id));
        Assert.Empty(await fresh.Payments.ToListAsync());
    }

    [PostgresFact]
    public async Task Expiration_during_provider_call_preserves_charge_and_escalates_for_recovery()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var clock = new ManualTime();
        var (listing, _, market) = await SetupOrderAsync(db, clock, new SlowConfirmation(clock));
        var order = await market.CreateOrderAsync(listing.Id);
        Assert.Equal(clock.Now.AddMinutes(15), order.ExpiresAtUtc);
        var payment = await market.PayAsync(order.Id, "slow-confirmation");
        Assert.Equal(OrderStatus.Expired, (await db.Orders.SingleAsync()).Status);
        Assert.Equal(PaymentStatus.NeedsReview, payment.Status);
        Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.EventType == FinancialEvent.PaymentConfirmed));
        Assert.Equal(payment.Amount, (await db.FinancialEvents.SingleAsync()).Amount);
    }

    [PostgresFact]
    public async Task Current_price_and_currency_are_checked_independently_of_seller_workflow()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (listing, _, market) = await SetupOrderAsync(db);
        var first = await market.CreateOrderAsync(listing.Id);
        await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, 29));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(first.Id, "price-change-payment"));
        var second = await market.CreateOrderAsync(listing.Id);
        await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Currency, "USD"));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(second.Id, "currency-change-payment"));
        Assert.All(await db.Orders.ToListAsync(), x => Assert.Equal(OrderStatus.Invalidated, x.Status));
        Assert.Equal(28, (await market.BuyerOrderAsync(first.Id))!.Total);
        Assert.Empty(await db.Payments.ToListAsync());
    }

    [PostgresFact]
    public async Task Reservation_release_reapproval_and_archive_never_revive_old_orders()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (listing, _, market) = await SetupOrderAsync(db);
        var seller = new ListingService(db, new SellerActor(listing.Seller!.UserId));
        var admin = new ListingService(db, new MediaActor(Guid.NewGuid(), true));
        var first = await market.CreateOrderAsync(listing.Id);
        await seller.ManageAsync(listing.Id, "reserve");
        await seller.ManageAsync(listing.Id, "release");
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(first.Id, "release-old-order"));
        var second = await market.CreateOrderAsync(listing.Id);
        await seller.UpdateAsync(listing.Id, "Other lamp", "Changed", "Used", 28, listing.CategoryId, true);
        await admin.ReviewAsync(listing.Id, true);
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(second.Id, "republish-old-order"));
        var third = await market.CreateOrderAsync(listing.Id);
        await seller.ManageAsync(listing.Id, "archive");
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(third.Id, "archived-old-order"));
        Assert.Equal(3, await db.Orders.CountAsync(x => x.Status == OrderStatus.Invalidated));
        Assert.Empty(await db.Payments.ToListAsync());
    }

    [PostgresFact]
    public async Task Upgrade_preserves_paid_and_cancelled_orders_and_closes_legacy_attempts()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (listing, _, market) = await SetupOrderAsync(db);
        var order = await market.CreateOrderAsync(listing.Id);
        await db.Database.MigrateAsync("20261226142806_PendingCoverChoice");
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE marketplace_orders SET "Status" = 0, "CreatedAtUtc" = CURRENT_TIMESTAMP;
            INSERT INTO marketplace_orders
                ("Id","ListingId","BuyerId","SellerId","Total","Currency","Status","PaymentStatus",
                 "DeliveryStatus","DisputeStatus","PayoutStatus","CreatedAtUtc")
            SELECT gen_random_uuid(),"ListingId","BuyerId","SellerId","Total","Currency",n,
                   CASE WHEN n=3 THEN 1 ELSE 0 END,0,0,0,CURRENT_TIMESTAMP - interval '1 hour'
            FROM marketplace_orders CROSS JOIN (VALUES (0),(3),(4)) AS sample(n)
            """);
        await db.Database.MigrateAsync();
        var rows = await db.Orders.AsNoTracking().ToListAsync();
        Assert.Equal(OrderStatus.Invalidated, rows.Single(x => x.Id == order.Id).Status);
        Assert.Equal([OrderStatus.Completed, OrderStatus.Cancelled, OrderStatus.Expired, OrderStatus.Invalidated],
            rows.Select(x => x.Status).Order().ToArray());
        Assert.All(rows, x => Assert.Equal(x.CreatedAtUtc.AddMinutes(15), x.ExpiresAtUtc));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CancelAsync(rows.Single(x => x.Status == OrderStatus.Completed).Id));
    }

    [PostgresFact]
    public async Task Category_and_seller_eligibility_are_rechecked_before_payment()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (listing, _, market) = await SetupOrderAsync(db);
        var first = await market.CreateOrderAsync(listing.Id);
        await db.Categories.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(first.Id, "category-inactive"));
        await db.Categories.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true));
        var second = await market.CreateOrderAsync(listing.Id);
        await db.Sellers.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SellerStatus.Suspended));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(second.Id, "seller-suspended"));
        Assert.Equal(2, await db.Orders.CountAsync(x => x.Status == OrderStatus.Invalidated));
        Assert.Empty(await db.Payments.ToListAsync());
    }

    [PostgresFact]
    public async Task History_and_competing_sale_distinguish_expired_from_open_attempts()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var clock = new ManualTime();
        var (listing, _, market) = await SetupOrderAsync(db, clock);
        var old = await market.CreateOrderAsync(listing.Id);
        clock.Now = old.ExpiresAtUtc;
        Assert.Equal(OrderStatus.Expired, (await market.BuyerOrdersAsync()).Single().Status);
        var winner = await market.CreateOrderAsync(listing.Id);
        var loser = await market.CreateOrderAsync(listing.Id);
        await market.PayAsync(winner.Id, "winning-payment-key");
        Assert.Equal(OrderStatus.Expired, (await db.Orders.SingleAsync(x => x.Id == old.Id)).Status);
        Assert.Equal(OrderStatus.Invalidated, (await db.Orders.SingleAsync(x => x.Id == loser.Id)).Status);
        await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ListingStatus.Published));
        Assert.Null(await market.GetListingAsync(listing.Id));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CreateOrderAsync(listing.Id));
    }

    [PostgresFact]
    public async Task Downgrade_does_not_restore_payability_in_the_previous_application()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var clock = new ManualTime();
        var (listing, _, market) = await SetupOrderAsync(db, clock);
        var expired = await market.CreateOrderAsync(listing.Id);
        clock.Now = expired.ExpiresAtUtc;
        Assert.Equal(OrderStatus.Expired, (await market.BuyerOrderAsync(expired.Id))!.Status);
        await market.CreateOrderAsync(listing.Id);
        var seller = new ListingService(db, new SellerActor(listing.Seller!.UserId), clock);
        await seller.ManageAsync(listing.Id, "reserve");
        await seller.ManageAsync(listing.Id, "release");
        await market.CreateOrderAsync(listing.Id);
        await db.Database.MigrateAsync("20261226142806_PendingCoverChoice");
        Assert.Equal(3, await db.Orders.CountAsync(x => x.Status == OrderStatus.Cancelled));
    }
}
