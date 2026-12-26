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
}
