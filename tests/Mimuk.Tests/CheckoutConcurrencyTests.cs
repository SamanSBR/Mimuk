using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    private sealed class Buyer(Guid userId) : IActorContext
    {
        public Task<Guid> GetUserIdAsync() => Task.FromResult(userId);
        public Task<bool> IsAdministratorAsync() => Task.FromResult(false);
    }

    [PostgresFact]
    public async Task Parallel_circuits_reuse_checkout_and_confirm_exactly_once_at_persisted_price()
    {
        await using var a = app.Services.CreateAsyncScope();
        await using var b = app.Services.CreateAsyncScope();
        var db = a.ServiceProvider.GetRequiredService<MimukDbContext>();
        var other = b.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = new Listing
        {
            Category = new CatalogCategory { Name = "Home", Slug = "home" },
            Seller = new SellerProfile { User = new ApplicationUser { Id = Guid.NewGuid() }, Status = SellerStatus.Approved },
            Title = "Lamp", Price = 28, Status = ListingStatus.Published
        };
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        // The first circuit still tracks the old price.
        await other.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, 34.75m));
        var actor = new Buyer(buyer.Id);
        var one = new MarketplaceService(db, actor, new SimulatedPaymentProvider());
        var two = new MarketplaceService(other, actor, new SimulatedPaymentProvider());
        var attempt = Guid.NewGuid();
        var orders = await Task.WhenAll(one.CreateOrderAsync(listing.Id, attempt), two.CreateOrderAsync(listing.Id, attempt));
        Assert.All(orders, order => Assert.Equal(34.75m, order.Total));
        Assert.Single(await db.Orders.ToListAsync());

        var confirmations = await Task.WhenAll(one.PayAsync(attempt, "first-payment-key"), two.PayAsync(attempt, "other-payment-key"));
        Assert.Equal(confirmations[0].Id, confirmations[1].Id);
        Assert.Equal(34.75m, (await db.Payments.SingleAsync()).Amount);
        Assert.Equal(34.75m, (await db.FinancialEvents.SingleAsync()).Amount);
        Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task Different_buyers_racing_for_one_listing_create_exactly_one_payment()
    {
        await using var a = app.Services.CreateAsyncScope();
        await using var b = app.Services.CreateAsyncScope();
        var db = a.ServiceProvider.GetRequiredService<MimukDbContext>();
        var other = b.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyerOne = new ApplicationUser { Id = Guid.NewGuid() };
        var buyerTwo = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyerOne, buyerTwo, listing);
        await db.SaveChangesAsync();
        var orderOne = await new MarketplaceService(db, new Buyer(buyerOne.Id), new SimulatedPaymentProvider()).CreateOrderAsync(listing.Id);
        var orderTwo = await new MarketplaceService(other, new Buyer(buyerTwo.Id), new SimulatedPaymentProvider()).CreateOrderAsync(listing.Id);
        var first = new MarketplaceService(db, new Buyer(buyerOne.Id), new SimulatedPaymentProvider());
        var second = new MarketplaceService(other, new Buyer(buyerTwo.Id), new SimulatedPaymentProvider());

        var results = await Task.WhenAll(
            Capture(() => first.PayAsync(orderOne.Id, "buyer-one-payment-key")),
            Capture(() => second.PayAsync(orderTwo.Id, "buyer-two-payment-key")));

        Assert.Single(results, x => x is null);
        Assert.Single(await db.Payments.AsNoTracking().Where(x => x.Status == PaymentStatus.Confirmed).ToListAsync());
        Assert.Equal(1, await db.Payments.AsNoTracking().CountAsync());
        Assert.Equal(ListingStatus.Sold, (await db.Listings.AsNoTracking().SingleAsync(x => x.Id == listing.Id)).Status);
        Assert.Equal(1, await db.Orders.AsNoTracking().CountAsync(x => x.Status == OrderStatus.AwaitingDelivery));
        Assert.Equal(1, await db.Orders.AsNoTracking().CountAsync(x => x.Status == OrderStatus.Invalidated));
    }

    [PostgresFact]
    public async Task Reservation_and_archival_race_safely_with_checkout()
    {
        await using var a = app.Services.CreateAsyncScope();
        await using var b = app.Services.CreateAsyncScope();
        var db = a.ServiceProvider.GetRequiredService<MimukDbContext>();
        var other = b.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var sellerUser = new ApplicationUser { Id = Guid.NewGuid() };
        var seller = new SellerProfile { User = sellerUser, Status = SellerStatus.Approved };
        var listings = new[] { NewListing(seller), NewListing(seller) };
        db.AddRange(buyer, seller);
        db.Listings.AddRange(listings);
        await db.SaveChangesAsync();

        foreach (var (listing, action, key) in new[]
                 { (listings[0], "reserve", "reserve-race-payment"), (listings[1], "archive", "archive-race-payment") })
        {
            var order = await new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider()).CreateOrderAsync(listing.Id);
            var checkout = new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider());
            var sellerService = new ListingService(other, new SellerActor(sellerUser.Id));
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var paymentResult = Capture(async () => { await gate.Task; await checkout.PayAsync(order.Id, key); });
            var sellerResult = Capture(async () => { await gate.Task; await sellerService.ManageAsync(listing.Id, action); });
            gate.SetResult();
            var results = await Task.WhenAll(paymentResult, sellerResult);

            Assert.Single(results, x => x is null);
            var actual = await db.Listings.AsNoTracking().SingleAsync(x => x.Id == listing.Id);
            Assert.Contains(actual.Status, new[] { ListingStatus.Sold, action == "reserve" ? ListingStatus.Reserved : ListingStatus.Archived });
            var orderState = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == order.Id);
            Assert.Equal(actual.Status == ListingStatus.Sold ? OrderStatus.AwaitingDelivery : OrderStatus.Invalidated, orderState.Status);
            Assert.Equal(actual.Status == ListingStatus.Sold ? 1 : 0, await db.Payments.AsNoTracking().CountAsync(x => x.OrderId == order.Id));
        }
    }

    [PostgresFact]
    public async Task Provider_and_database_failures_leave_order_and_listing_unchanged()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var service = new MarketplaceService(db, new Buyer(buyer.Id), new ThrowingProvider());
        var order = await service.CreateOrderAsync(listing.Id);

        await Assert.ThrowsAsync<IOException>(() => service.PayAsync(order.Id, "provider-throws-key"));
        Assert.Equal(OrderStatus.Created, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == order.Id)).Status);
        Assert.Equal(ListingStatus.Published, (await db.Listings.AsNoTracking().SingleAsync(x => x.Id == listing.Id)).Status);
        Assert.Equal(PaymentStatus.Unknown, (await db.Payments.AsNoTracking().SingleAsync()).Status);

        var statePath = Path.Combine(Path.GetTempPath(), $"mimuk-payment-db-failure-{Guid.NewGuid():N}.json");
        var provider = new SimulatedPaymentProvider(statePath);
        await provider.ConfirmAsync(order.Id, order.Total, order.Currency, $"mimuk-payment-{order.Id:N}", CancellationToken.None);
        var confirmedService = new MarketplaceService(db, new Buyer(buyer.Id), provider);
        await Assert.ThrowsAsync<DomainRuleException>(() => confirmedService.CreateOrderAsync(listing.Id));
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE financial_events ADD CONSTRAINT fail_test_event CHECK (\"Amount\" < 0) NOT VALID");
        await Assert.ThrowsAsync<DbUpdateException>(() => confirmedService.PayAsync(order.Id, "provider-throws-key"));
        Assert.Equal(OrderStatus.Created, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == order.Id)).Status);
        Assert.Equal(ListingStatus.Published, (await db.Listings.AsNoTracking().SingleAsync(x => x.Id == listing.Id)).Status);
        Assert.Equal(PaymentStatus.Unknown, (await db.Payments.AsNoTracking().SingleAsync()).Status);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE financial_events DROP CONSTRAINT fail_test_event");
        Assert.Empty(await db.FinancialEvents.ToListAsync());
        await confirmedService.PayAsync(order.Id, "provider-throws-key");
        Assert.Equal(OrderStatus.AwaitingDelivery, (await confirmedService.BuyerOrderAsync(order.Id))!.Status);
        Assert.Single(await db.FinancialEvents.ToListAsync());
        Assert.Equal(PaymentStatus.Confirmed, (await db.Payments.AsNoTracking().SingleAsync()).Status);
        if (File.Exists(statePath)) File.Delete(statePath);
        if (File.Exists(statePath + ".refunds.json")) File.Delete(statePath + ".refunds.json");
    }

    private static Listing NewListing(SellerProfile? seller = null) => new()
    {
        Category = new CatalogCategory { Name = "Home " + Guid.NewGuid().ToString("N"), Slug = "home-" + Guid.NewGuid().ToString("N") },
        Seller = seller ?? new SellerProfile { User = new ApplicationUser { Id = Guid.NewGuid() }, Status = SellerStatus.Approved },
        Title = "Lamp", Description = "A lamp", Condition = "Used", Price = 28, Status = ListingStatus.Published
    };

    private static async Task<Exception?> Capture(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception ex) { return ex; }
    }

    private sealed class SellerActor(Guid userId) : IActorContext
    {
        public Task<Guid> GetUserIdAsync() => Task.FromResult(userId);
        public Task<bool> IsAdministratorAsync() => Task.FromResult(false);
    }

    private sealed class ThrowingProvider : IPaymentProvider
    {
        public Task<ProviderPaymentResult> ConfirmAsync(Guid orderId, decimal amount, string currency, string idempotencyKey, CancellationToken cancellationToken) =>
            throw new IOException("Simulated provider interruption.");
    }
}
