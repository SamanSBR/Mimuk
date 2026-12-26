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
    public async Task Listing_lifecycle_service_enforces_owner_and_admin_boundaries()
    {
        await using var db = CreateDb();
        var sellerId = Guid.NewGuid();
        var category = new CatalogCategory { Name = "Objects", Slug = "objects" };
        var listing = new Listing
        {
            Seller = new SellerProfile { UserId = sellerId, StoreName = "Owner", Status = SellerStatus.Approved },
            Category = category, Title = "Vase", Description = "Stoneware", Condition = "New", Price = 20,
            Status = ListingStatus.PendingReview
        };
        db.Add(listing);
        await db.SaveChangesAsync();
        var actor = new FakeActor(Guid.NewGuid());
        var service = new ListingService(db, actor);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ManageAsync(listing.Id, "archive"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.UpdateAsync(listing.Id, "Changed", "Text", "New", 30, category.Id, true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewAsync(listing.Id, true));

        actor.UserId = sellerId;
        await Assert.ThrowsAsync<DomainRuleException>(() => service.ManageAsync(listing.Id, "reserve"));
        await Assert.ThrowsAsync<DomainRuleException>(() => service.ManageAsync(listing.Id, "unknown"));
        actor.IsAdministrator = true;
        await service.ReviewAsync(listing.Id, false, "Please clarify the description.");
        Assert.Equal(ListingStatus.Rejected, (await db.Listings.SingleAsync()).Status);
        Assert.Equal("Please clarify the description.", (await db.Listings.SingleAsync()).ModerationReason);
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
    public async Task Explicit_payment_rejection_is_persisted_without_replaying_the_provider_operation()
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
        Assert.Equal(ListingStatus.Published, (await db.Listings.SingleAsync()).Status);
        Assert.Equal(PaymentStatus.Failed, first.Status);
        provider.Confirmed = true;
        var second = await service.PayAsync(order.Id, "retryable-payment-key-2");

        Assert.Equal(PaymentStatus.Failed, first.Status);
        Assert.Equal(PaymentStatus.Failed, second.Status);
        Assert.Single(await db.Payments.ToListAsync());
        Assert.Empty(await db.FinancialEvents.ToListAsync());
        Assert.Equal(ListingStatus.Published, (await db.Listings.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Admin_operations_deny_non_admins_before_accessing_records()
    {
        await using var db = CreateDb();
        var actor = new FakeActor(Guid.NewGuid());
        var cms = new CmsService(db, actor);
        var sellers = new SellerService(db, actor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new CatalogService(db, actor).CreateCategoryAsync("Decor", "decor"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => cms.GetBannerForEditingAsync("en"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => cms.SaveBannerAsync(new CmsBanner { Title = "Draft" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sellers.PendingAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sellers.ReviewAsync(Guid.NewGuid(), true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new MarketplaceService(db, actor, new SimulatedPaymentProvider()).AdminOrdersAsync());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Only_approved_seller_can_submit_and_only_reviewed_active_listings_are_discoverable()
    {
        await using var db = CreateDb();
        var actor = new FakeActor(Guid.NewGuid());
        var sellers = new SellerService(db, actor);
        var listings = new ListingService(db, actor);
        var market = new MarketplaceService(db, actor, new SimulatedPaymentProvider());
        var draft = new Listing { Title = "Bowl", Description = "Ceramic", Price = 16, SellerId = Guid.NewGuid() };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => listings.SubmitAsync(draft));
        var seller = await sellers.ApplyAsync("Studio", "");
        await Assert.ThrowsAsync<DomainRuleException>(() => sellers.ApplyAsync("Duplicate", ""));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => listings.SubmitAsync(draft));
        actor.IsAdministrator = true;
        await sellers.ReviewAsync(seller.Id, true);
        await Assert.ThrowsAsync<DomainRuleException>(() => sellers.ReviewAsync(seller.Id, false));
        var category = await new CatalogService(db, actor).CreateCategoryAsync("Ceramics", "ceramics");
        actor.IsAdministrator = false;
        await Assert.ThrowsAsync<DomainRuleException>(() => listings.SubmitAsync(draft));
        draft.CategoryId = category.Id;
        await listings.SubmitAsync(draft);
        Assert.Equal(seller.Id, draft.SellerId);
        Assert.Null(await market.GetListingAsync(draft.Id));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CreateOrderAsync(draft.Id));
        actor.IsAdministrator = true;
        await listings.ReviewAsync(draft.Id, true);
        await Assert.ThrowsAsync<DomainRuleException>(() => listings.ReviewAsync(draft.Id, false, "late review"));
        Assert.Single(await market.BrowseListingsAsync("Bowl", "ceramics"));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CreateOrderAsync(draft.Id));
        seller.Status = SellerStatus.Suspended;
        await db.SaveChangesAsync();
        actor.UserId = Guid.NewGuid();
        Assert.Empty(await market.BrowseListingsAsync());
        Assert.Null(await market.GetListingAsync(draft.Id));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CreateOrderAsync(draft.Id));
    }

    [Fact]
    public async Task Order_visibility_and_replays_are_scoped_to_the_purchase()
    {
        await using var db = CreateDb();
        var sellerId = Guid.NewGuid();
        var buyer = Guid.NewGuid();
        var listing = new Listing
        {
            Seller = new SellerProfile { UserId = sellerId, Status = SellerStatus.Approved },
            Category = new CatalogCategory { Name = "Home", Slug = "home" },
            Title = "Lamp", Price = 24, Status = ListingStatus.Published
        };
        db.Add(listing);
        await db.SaveChangesAsync();
        var actor = new FakeActor(buyer);
        var market = new MarketplaceService(db, actor, new SimulatedPaymentProvider());
        var order = await market.CreateOrderAsync(listing.Id);
        var another = await market.CreateOrderAsync(listing.Id);
        const string key = "test-payment-attempt";
        await market.PayAsync(order.Id, key);
        await Assert.ThrowsAsync<DomainRuleException>(() => market.PayAsync(another.Id, key));
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CreateOrderAsync(Guid.NewGuid(), order.Id));
        Assert.Equal(2, (await market.BuyerOrdersAsync()).Count);
        Assert.Empty(await market.SellerOrdersAsync());
        actor.UserId = sellerId;
        Assert.Empty(await market.BuyerOrdersAsync());
        Assert.Equal(2, (await market.SellerOrdersAsync()).Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => market.PayAsync(order.Id, key));
        actor.UserId = Guid.NewGuid();
        Assert.Empty(await market.BuyerOrdersAsync());
        Assert.Empty(await market.SellerOrdersAsync());
        await Assert.ThrowsAsync<DomainRuleException>(() => market.CreateOrderAsync(listing.Id, order.Id));
        actor.IsAdministrator = true;
        Assert.Equal(2, (await market.AdminOrdersAsync()).Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => market.PayAsync(another.Id, "other-payment-attempt"));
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
