using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Cms;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Tests;

public sealed class ApplicationWorkflowTests
{
    [Fact]
    public async Task Paid_order_is_owned_by_buyer_and_duplicate_confirmation_records_once()
    {
        await using var db = CreateDb();
        var buyerId = Guid.NewGuid();
        var sellerUserId = Guid.NewGuid();
        var seller = new SellerProfile { UserId = sellerUserId, StoreName = "Studio North", Status = SellerStatus.Approved };
        var category = new CatalogCategory { Name = "Home", Slug = "home" };
        var listing = new Listing
        {
            Seller = seller,
            Category = category,
            Title = "Handmade cup",
            Description = "Stoneware",
            Condition = "New",
            Price = 32m,
            Currency = "EUR",
            Status = ListingStatus.Published
        };
        db.AddRange(seller, category, listing);
        await db.SaveChangesAsync();

        var actor = new FakeActor(buyerId);
        var service = new MarketplaceService(db, actor, new SimulatedPaymentProvider());
        var order = await service.CreateOrderAsync(listing.Id);
        var payment = await service.PayAsync(order.Id, "idempotency-key-0001");
        var duplicate = await service.PayAsync(order.Id, "idempotency-key-0001");
        var repeatedWithAnotherKey = await service.PayAsync(order.Id, "another-idempotency-key");

        Assert.Equal(PaymentStatus.Confirmed, payment.Status);
        Assert.Equal(payment.Id, duplicate.Id);
        Assert.Equal(payment.Id, repeatedWithAnotherKey.Id);
        Assert.Equal(1, await db.FinancialEvents.CountAsync());
        Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.SingleAsync()).Status);

        actor.UserId = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PayAsync(order.Id, "idempotency-key-0002"));
    }

    [Fact]
    public async Task Listing_submission_checks_seller_ownership_and_admin_review()
    {
        await using var db = CreateDb();
        var userId = Guid.NewGuid();
        var seller = new SellerProfile { UserId = userId, StoreName = "Approved Studio", Status = SellerStatus.Approved };
        var category = new CatalogCategory { Name = "Objects", Slug = "objects" };
        db.AddRange(seller, category);
        await db.SaveChangesAsync();

        var actor = new FakeActor(userId);
        var listings = new ListingService(db, actor);
        var submitted = await listings.SubmitAsync(new Listing
        {
            CategoryId = category.Id,
            Title = "Small vase",
            Description = "Glazed ceramic",
            Condition = "New",
            Price = 18m
        });
        Assert.Equal(ListingStatus.PendingReview, submitted.Status);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => listings.ReviewAsync(submitted.Id, true));

        actor.IsAdministrator = true;
        await listings.ReviewAsync(submitted.Id, true);
        Assert.Equal(ListingStatus.Published, (await db.Listings.SingleAsync()).Status);
    }

    [Fact]
    public async Task Cms_published_banner_is_readable_without_admin_session_and_rejects_external_link()
    {
        await using var db = CreateDb();
        var actor = new FakeActor(Guid.NewGuid()) { IsAdministrator = true };
        var cms = new CmsService(db, actor);
        var banner = await cms.SaveBannerAsync(new CmsBanner
        {
            Locale = "fa-IR",
            Title = "انتخاب‌های تازه",
            Body = "",
            ActionLabel = "مشاهده",
            ActionUrl = "/search",
            IsPublished = true
        });
        Assert.Equal("fa", banner.Locale);
        actor.IsAdministrator = false;
        Assert.Equal(banner.Id, (await cms.GetPublishedBannerAsync("fa"))?.Id);

        actor.IsAdministrator = true;
        banner.ActionUrl = "https://example.com";
        await Assert.ThrowsAsync<DomainRuleException>(() => cms.SaveBannerAsync(banner));
    }

    [Fact]
    public async Task Failed_payment_can_be_retried_without_duplicate_financial_events()
    {
        await using var db = CreateDb();
        var buyerId = Guid.NewGuid();
        var seller = new SellerProfile { UserId = Guid.NewGuid(), StoreName = "Studio", Status = SellerStatus.Approved };
        var category = new CatalogCategory { Name = "Objects", Slug = "objects" };
        var listing = new Listing { Seller = seller, Category = category, Title = "Cup", Description = "Stoneware", Condition = "New", Price = 10m, Status = ListingStatus.Published };
        db.AddRange(seller, category, listing);
        await db.SaveChangesAsync();
        var actor = new FakeActor(buyerId);
        var provider = new SwitchablePaymentProvider();
        var service = new MarketplaceService(db, actor, provider);
        var order = await service.CreateOrderAsync(listing.Id);

        var first = await service.PayAsync(order.Id, "retryable-payment-key-1");
        provider.Confirmed = true;
        var second = await service.PayAsync(order.Id, "retryable-payment-key-2");

        Assert.Equal(PaymentStatus.Failed, first.Status);
        Assert.Equal(PaymentStatus.Confirmed, second.Status);
        Assert.Equal(2, await db.Payments.CountAsync());
        Assert.Single(await db.FinancialEvents.ToListAsync());
    }

    private static MimukDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<MimukDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MimukDbContext(options);
    }

    private sealed class FakeActor(Guid userId) : IActorContext
    {
        public Guid UserId { get; set; } = userId;
        public bool IsAdministrator { get; set; }
        public Task<Guid> GetUserIdAsync() => Task.FromResult(UserId);
        public Task<bool> IsAdministratorAsync() => Task.FromResult(IsAdministrator);
    }

    private sealed class SwitchablePaymentProvider : IPaymentProvider
    {
        public bool Confirmed { get; set; }
        public Task<ProviderPaymentResult> ConfirmAsync(Guid orderId, decimal amount, string currency, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderPaymentResult(Confirmed, $"TEST-{idempotencyKey}", "test provider"));
    }
}
