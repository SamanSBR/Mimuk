using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Discovery;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Media;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task Discovery_ranks_models_and_normalizes_persian_english_and_typos()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (search, listings) = await SeedDiscoveryAsync(db);

        async Task<string> First(string query) => (await search.SearchAsync(new(Query: query))).Cards.First().Title;

        Assert.Equal("ThinkPad T14s", await First("ThinkPad T14s"));
        Assert.Equal("Lenovo ThinkPad T14", await First("thinkpad t14"));
        Assert.Equal("Thinkpd T14s renewed", await First("Thinkpd T14s"));
        Assert.Contains((await search.SearchAsync(new(Query: "Thinkpd T14s"))).Cards, x => x.Title == "ThinkPad T14s");
        Assert.Equal("لپ‌تاپ لنوو ThinkPad T14s", await First("لپ تاپ لنوو T14s"));
        Assert.Equal("لپ‌تاپ لنوو ThinkPad T14s", await First("لپ‌تاپ"));
        Assert.Equal("لپ‌تاپ لنوو ThinkPad T14s", await First("لنوو"));
        Assert.Equal("آيفون ١٣", await First("آیفون ۱۳"));
        Assert.Equal("iPhone 13", await First("iPhone 13"));
        Assert.Equal("RTX 3060", await First("rtx ۳۰۶۰"));
        Assert.Equal("سامسونگ A33", await First("سامسونگ a٣٣"));
        Assert.Equal("سامسونگ A33", await First("گوشي A33"));
        Assert.DoesNotContain((await search.SearchAsync(new(Query: "iPhone 13"))).Cards, x => x.Title == "آيفون ١٣");

        var exact = await search.SearchAsync(new(Query: "ThinkPad T14s"));
        Assert.Equal(listings[0].Id, exact.Cards[0].Id);
        Assert.True(exact.Cards.FindIndex(x => x.Title.StartsWith("Thinkpd")) >
            exact.Cards.FindIndex(x => x.Title.StartsWith("Canvas")));
    }

    [PostgresFact]
    public async Task Discovery_combines_public_facets_paginates_and_excludes_private_data()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var (search, listings) = await SeedDiscoveryAsync(db);

        var filtered = await search.SearchAsync(new("thinkpad", "electronics", "Used", 200m, 450m,
            "EUR", true, 7, "price-high"));
        var only = Assert.Single(filtered.Cards);
        Assert.Equal(listings[0].Id, only.Id);
        Assert.NotNull(only.Cover);
        Assert.Equal(1, filtered.Count);
        Assert.Equal(0, (await search.SearchAsync(new(Category: "phones", Photos: true))).Count);
        Assert.Equal(0, (await search.SearchAsync(new(Query: "private-only"))).Count);
        Assert.Empty(await search.SuggestAsync("private only"));
        Assert.DoesNotContain("Private condition", filtered.Conditions);
        Assert.DoesNotContain(filtered.Categories, x => x.Slug == "private-only");
        Assert.Contains(await search.SuggestAsync("electron"), x => x.Category == "electronics");

        var first = await search.SearchAsync(new(Query: "spares", Sort: "price-low"));
        var second = await search.SearchAsync(new(Query: "spares", Sort: "price-low", Page: 2));
        Assert.Equal(30, first.Count);
        Assert.Equal(24, first.Cards.Count);
        Assert.Equal(6, second.Cards.Count);
        Assert.Empty(first.Cards.Select(x => x.Id).Intersect(second.Cards.Select(x => x.Id)));
        Assert.Equal(first.Cards.Select(x => x.Id), first.Cards.Select(x => x.Id).Order());
        Assert.Equal(second.Cards.Select(x => x.Id), (await search.SearchAsync(new(Query: "spares", Sort: "price-low", Page: int.MaxValue))).Cards.Select(x => x.Id));
        Assert.Equal(1, (await search.SearchAsync(new(Query: "spares", Currency: "USD", Sort: "price-high"))).Count);
        Assert.Equal(0, (await search.SearchAsync(new(Query: "qzxzzqzx"))).Count);
    }

    private static async Task<(DiscoveryService Search, List<Listing> Listings)> SeedDiscoveryAsync(MimukDbContext db)
    {
        await db.Database.MigrateAsync();
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var account = new ApplicationUser { UserName = "discovery@example.test" };
        var blockedAccount = new ApplicationUser { UserName = "blocked@example.test" };
        var seller = new SellerProfile { User = account, StoreName = "Discovery seller", Status = SellerStatus.Approved };
        var blocked = new SellerProfile { User = blockedAccount, StoreName = "Suspended seller", Status = SellerStatus.Suspended };
        var parent = new CatalogCategory { Name = "Electronics", Slug = "electronics" };
        var laptops = new CatalogCategory { Name = "Laptops", Slug = "laptops", Parent = parent };
        var phones = new CatalogCategory { Name = "گوشی", Slug = "phones", Parent = parent };
        var privateCategory = new CatalogCategory { Name = "Private only", Slug = "private-only" };
        var inactive = new CatalogCategory { Name = "Inactive", Slug = "inactive", IsActive = false };
        var rows = new List<Listing>();

        Listing Add(string title, CatalogCategory? category = null, decimal price = 300m)
        {
            var listing = new Listing
            {
                Id = new Guid($"00000000-0000-0000-0000-{rows.Count + 1:D12}"), Seller = seller,
                Category = category ?? laptops, Title = title, Description = "Test stock", Condition = "Used",
                Price = price, Status = ListingStatus.Published, CreatedAtUtc = now.AddDays(-40),
                PublishedAtUtc = now.AddDays(-2)
            };
            rows.Add(listing);
            return listing;
        }

        var exact = Add("ThinkPad T14s");
        Add("Lenovo ThinkPad T14");
        Add("Thinkpd T14s renewed").PublishedAtUtc = now;
        Add("Canvas case").Description = "Fits ThinkPad T14s";
        Add("لپ‌تاپ لنوو ThinkPad T14s");
        Add("آيفون ١٣", phones);
        Add("iPhone 13", phones);
        Add("RTX 3060");
        var samsung = Add("سامسونگ A33", phones);
        var draft = Add("Private only draft", privateCategory);
        draft.Status = ListingStatus.Draft;
        draft.Condition = "Private condition";
        Add("Private only suspended", privateCategory).Seller = blocked;
        Add("Private only inactive", inactive);
        var bought = Add("Private only purchased", privateCategory);
        db.Orders.Add(new MarketplaceOrder
        {
            Listing = bought, Buyer = blockedAccount, SellerId = seller.Id, PaymentStatus = PaymentStatus.Confirmed,
            ExpiresAtUtc = now, Total = bought.Price
        });
        for (var index = 0; index < 30; index++) Add($"Spares lot {index:D2}");
        Add("Spares USD", price: 1m).Currency = "USD";

        void Photo(Listing listing, MediaStatus status, Guid owner)
        {
            var asset = new MediaAsset
            {
                OwnerId = owner, ClientUploadId = listing.Id, StorageKey = listing.Id.ToString("N"), Status = status
            };
            db.ListingMedia.Add(new ListingMedia { ListingId = listing.Id, Asset = asset });
        }

        db.Listings.AddRange(rows);
        await db.SaveChangesAsync();
        Photo(exact, MediaStatus.Approved, account.Id); // Approved fallback without a designated cover.
        Photo(samsung, MediaStatus.Pending, account.Id);
        Photo(rows[6], MediaStatus.Approved, blockedAccount.Id);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (new DiscoveryService(db, new DiscoveryClock(now)), rows);
    }

    private sealed class DiscoveryClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
