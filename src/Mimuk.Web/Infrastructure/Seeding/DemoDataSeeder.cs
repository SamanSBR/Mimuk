using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Cms;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Web.Infrastructure.Seeding;

/// <summary>Additive, deterministic local demo data. It never removes or updates existing records.</summary>
public sealed class DemoDataSeeder(
    MimukDbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole<Guid>> roles)
{
    private static readonly DateTimeOffset Epoch = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly (string Name, string[] Children)[] Catalog =
    [
        ("Computers", ["Laptops", "Desktops", "Components", "Monitors", "Accessories", "Peripherals"]),
        ("Mobile phones", ["Smartphones", "Feature phones", "Cases", "Chargers"]),
        ("Consumer electronics", ["Audio", "Home audio", "TV and video", "Smart home"]),
        ("Gaming", ["Consoles", "Games", "Controllers", "Collectibles"]),
        ("Fashion", ["Clothing", "Shoes", "Bags", "Jewellery"]),
        ("Home and kitchen", ["Furniture", "Lighting", "Kitchenware", "Decor"]),
        ("Books", ["Fiction", "Nonfiction", "Art books", "Children's books"]),
        ("Sports", ["Cycling", "Outdoor", "Fitness", "Team sports"]),
        ("Automotive", ["Car accessories", "Tools", "Parts", "Motorcycle"]),
        ("Collectibles", ["Vintage objects", "Stamps", "Coins", "Memorabilia"]),
        ("Photography", ["Cameras", "Lenses", "Film", "Studio equipment"]),
        ("Tools", ["Hand tools", "Power tools", "Workshop", "Garden tools"])
    ];
    private static readonly string[] Conditions = ["Like new", "Very good", "Good", "Refurbished", "New"];
    private static readonly Dictionary<string, string[]> ProductTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Computers"] = ["ThinkPad T14 business laptop", "MacBook Air M2 laptop", "Ryzen 7 desktop workstation", "Dell UltraSharp 27-inch monitor", "Keychron mechanical keyboard", "USB-C docking station"],
        ["Mobile phones"] = ["Pixel 8 smartphone", "iPhone 13 mini", "Galaxy S23 smartphone", "Fairphone 5 handset", "MagSafe leather case", "65W USB-C travel charger"],
        ["Consumer electronics"] = ["Sony WH-1000XM5 headphones", "Bose SoundLink portable speaker", "Denon stereo amplifier", "Epson Full HD projector", "Sonos One smart speaker", "Philips Hue starter set"],
        ["Gaming"] = ["Nintendo Switch OLED console", "PlayStation 5 DualSense controller", "Xbox Series wireless controller", "Steam Deck travel case", "Hades for Nintendo Switch", "8BitDo arcade stick"],
        ["Fashion"] = ["Vintage wool overcoat", "Leather crossbody shoulder bag", "Hand stitched canvas tote", "Merino crewneck sweater", "Leather Chelsea boots", "Sterling silver signet ring"],
        ["Home and kitchen"] = ["Oak side table", "Brass adjustable desk lamp", "Stoneware dinner set", "Linen cushion cover pair", "Cast iron Dutch oven", "Wool flatweave runner rug"],
        ["Books"] = ["The illustrated garden handbook", "Modern architecture: a field guide", "Collected short stories, hardcover", "The practical home cook", "Children's atlas of the world", "Independent design annual"],
        ["Sports"] = ["Steel frame commuter bicycle", "Ultralight two person tent", "Adjustable kettlebell set", "Leather football boots", "Carbon trekking poles", "Indoor cycling trainer"],
        ["Automotive"] = ["Portable 12V air compressor", "Classic leather steering wheel", "Aluminium roof rack crossbars", "OBD-II diagnostic reader", "Compact jump starter pack", "Workshop trolley jack"],
        ["Collectibles"] = ["Mid-century ceramic vase", "Framed 1970s travel poster", "Brass desk globe", "Vintage mechanical camera", "Hand painted porcelain bowl", "First edition poetry collection"],
        ["Photography"] = ["Fujifilm X-T30 mirrorless camera", "Canon EF 50mm f/1.8 lens", "Olympus OM-1 film camera", "Godox compact flash kit", "Manfrotto travel tripod", "Nikon 35mm prime lens"],
        ["Tools"] = ["Wera precision screwdriver set", "Bosch 18V cordless drill", "Japanese pull saw", "Cast iron bench vice", "Makita random orbit sander", "Folding garden pruning saw"]
    };

    public static async Task RejectDemoAccountsAsync(MimukDbContext db)
    {
        var ids = Enumerable.Range(0, 20).Select(SellerEmail)
            .Concat(Enumerable.Range(0, 100).Select(BuyerEmail))
            .Append("admin@market.test").Select(email => Id($"user:{email}")).ToArray();
        if (await db.Users.AnyAsync(user => ids.Contains(user.Id)))
            throw new InvalidOperationException("This database contains demo accounts. Use a separate database outside Development.");
    }

    private static string SellerEmail(int i) => i == 0 ? "seller@market.test" : $"seller{i:00}@market.test";
    private static string BuyerEmail(int i) => i == 0 ? "buyer@market.test" : $"buyer{i:000}@market.test";

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        foreach (var roleName in new[] { "Administrator", "Seller", "Buyer" })
            if (!await roles.RoleExistsAsync(roleName))
                Ensure(await roles.CreateAsync(new IdentityRole<Guid> { Id = Id($"role:{roleName}"), Name = roleName, NormalizedName = roleName.ToUpperInvariant() }));

        var admin = await GetOrCreateUser("admin@market.test", "Mimuk Administrator", "admin", cancellationToken);
        await EnsureRole(admin, "Administrator");
        var sellerUsers = new List<ApplicationUser>(20);
        for (var i = 0; i < 20; i++)
        {
            var email = SellerEmail(i);
            var user = await GetOrCreateUser(email, StoreNames[i], "seller", cancellationToken);
            await EnsureRole(user, "Seller");
            sellerUsers.Add(user);
        }
        var buyerUsers = new List<ApplicationUser>(100);
        for (var i = 0; i < 100; i++)
        {
            var email = BuyerEmail(i);
            var user = await GetOrCreateUser(email, $"Buyer {i + 1:000}", "buyer", cancellationToken);
            await EnsureRole(user, "Buyer");
            buyerUsers.Add(user);
        }

        var categoryByName = new Dictionary<string, CatalogCategory>(StringComparer.OrdinalIgnoreCase);
        var sort = 0;
        foreach (var (name, children) in Catalog)
        {
            var parent = await GetOrCreateCategory(name, null, sort++);
            categoryByName[name] = parent;
            foreach (var childName in children)
                categoryByName[$"{name}/{childName}"] = await GetOrCreateCategory(childName, parent.Id, sort++, $"{parent.Slug}-{Slug(childName)}");
        }

        var sellers = new List<SellerProfile>(20);
        for (var i = 0; i < sellerUsers.Count; i++)
        {
            var user = sellerUsers[i];
            var profile = await db.Sellers.SingleOrDefaultAsync(x => x.UserId == user.Id, cancellationToken);
            if (profile is null)
            {
                profile = new SellerProfile
                {
                    Id = Id($"seller-profile:{i}"), UserId = user.Id, StoreName = StoreNames[i],
                    Description = StoreDescriptions[i % StoreDescriptions.Length], Status = i < 16 ? SellerStatus.Approved : i < 18 ? SellerStatus.PendingReview : SellerStatus.Suspended,
                    CreatedAtUtc = Epoch.AddDays(i * 5)
                };
                db.Sellers.Add(profile);
            }
            sellers.Add(profile);
        }
        await db.SaveChangesAsync(cancellationToken);

        var categoryIds = categoryByName.Values.DistinctBy(x => x.Id).Select(x => x.Id).ToArray();
        var listingIds = new Guid[500];
        var listingData = new Listing[500];
        var listingStatus = new[] { ListingStatus.Published, ListingStatus.Published, ListingStatus.Published, ListingStatus.Published, ListingStatus.PendingReview, ListingStatus.Draft, ListingStatus.Rejected, ListingStatus.Archived, ListingStatus.Sold, ListingStatus.Reserved };
        for (var i = 0; i < 500; i++)
        {
            var id = Id($"listing:{i}"); listingIds[i] = id;
            var seller = sellers[i % sellers.Count];
            var category = categoryByName.Values.DistinctBy(x => x.Id).ElementAt(i % categoryIds.Length);
            var parentName = category.ParentId is null ? category.Name : Catalog.First(x => categoryByName[x.Name].Id == category.ParentId).Name;
            var titleOptions = ProductTitles[parentName];
            var title = $"{titleOptions[(i / categoryIds.Length) % titleOptions.Length]} · {i + 1:000}";
            var price = decimal.Round(18m + ((i * 47) % 8500) + ((i % 9) * 0.9m), 2);
            var condition = Conditions[i % Conditions.Length];
            listingData[i] = new Listing
            {
                Id = id, SellerId = seller.Id, CategoryId = category.Id, Title = title,
                Description = $"{condition} condition, checked by the seller and ready for its next home. {parentName} pick, packed with care. Fixed price, one available.", Condition = condition,
                Price = price, Currency = "EUR", SellingMethod = SellingMethod.FixedPrice,
                Status = i < 70 ? ListingStatus.Sold : i < 360 ? ListingStatus.Published : listingStatus[(i - 360) % listingStatus.Length],
                CreatedAtUtc = Epoch.AddDays(20 + i % 330)
            };
        }
        var knownListingIds = await db.Listings.Select(x => x.Id).ToHashSetAsync(cancellationToken);
        db.Listings.AddRange(listingData.Where(x => !knownListingIds.Contains(x.Id)));
        await db.SaveChangesAsync(cancellationToken);

        var orderIds = Enumerable.Range(0, 200).Select(i => Id($"order:{i}")).ToArray();
        var knownOrderIds = await db.Orders.Select(x => x.Id).ToHashSetAsync(cancellationToken);
        var orders = new Dictionary<Guid, MarketplaceOrder>();
        for (var i = 0; i < 200; i++)
        {
            if (knownOrderIds.Contains(orderIds[i])) continue;
            var listing = listingData[i % 360];
            var status = i < 70 ? (i % 3 == 0 ? OrderStatus.Completed : i % 3 == 1 ? OrderStatus.Delivered : OrderStatus.AwaitingDelivery)
                : i < 100 ? OrderStatus.Expired : OrderStatus.Cancelled;
            var order = new MarketplaceOrder
            {
                Id = orderIds[i], ListingId = listing.Id, BuyerId = buyerUsers[i % buyerUsers.Count].Id,
                SellerId = sellers[i % sellers.Count].Id, Total = listing.Price, Currency = listing.Currency,
                Status = i < 70 ? OrderStatus.Created : status,
                PaymentStatus = i is >= 70 and < 85 ? PaymentStatus.Failed : PaymentStatus.Pending,
                ExpiresAtUtc = Epoch.AddDays(250 + i % 110).AddMinutes(15),
                CreatedAtUtc = Epoch.AddDays(250 + i % 110)
            };
            if (i < 70) order.ConfirmPayment();
            if (status is OrderStatus.Delivered or OrderStatus.Completed)
                order.MarkDelivered(sellers[i % sellers.Count].UserId, order.CreatedAtUtc.AddDays(1));
            if (status == OrderStatus.Completed)
                order.AcceptDelivery(order.BuyerId, order.CreatedAtUtc.AddDays(2));
            orders.Add(order.Id, order);
        }
        // Save new orders and their payment and eligibility records together.
        db.Orders.AddRange(orders.Values);

        var knownPaymentIds = await db.Payments.Select(x => x.Id).ToHashSetAsync(cancellationToken);
        for (var i = 0; i < 100; i++)
        {
            var id = Id($"payment:{i}");
            if (knownPaymentIds.Contains(id)) continue;
            var order = orders.GetValueOrDefault(orderIds[i])
                ?? await db.Orders.SingleAsync(x => x.Id == orderIds[i], cancellationToken);
            var status = i < 70 ? PaymentStatus.Confirmed : i < 85 ? PaymentStatus.Failed : PaymentStatus.Pending;
            var payment = new PaymentRecord
            {
                Id = id, OrderId = order.Id, IdempotencyKey = $"mimuk-demo-payment-{i:000}",
                ProviderReference = $"demo-ref-{i:000}", Amount = order.Total, Currency = order.Currency,
                Status = status, CreatedAtUtc = order.CreatedAtUtc
            };
            db.Payments.Add(payment);
            if (status == PaymentStatus.Confirmed)
                db.FinancialEvents.Add(new FinancialEvent
                {
                    Id = Id($"financial-event:{i}"), OrderId = order.Id, PaymentId = id,
                    EventType = FinancialEvent.PaymentConfirmed, Amount = payment.Amount, Currency = payment.Currency,
                    OccurredAtUtc = payment.CreatedAtUtc
                });
            if (order.AcceptedAtUtc is { } accepted && orders.ContainsKey(order.Id))
            {
                var eligibility = FinancialEvent.EligibilityFor(payment, accepted);
                eligibility.Id = Id($"payout-eligibility:{i}");
                db.FinancialEvents.Add(eligibility);
            }
        }

        for (var i = 0; i < 5; i++)
        {
            var id = Id($"cms-banner:{i}");
            if (await db.CmsBanners.AnyAsync(x => x.Id == id, cancellationToken)) continue;
            db.CmsBanners.Add(new CmsBanner
            {
                Id = id, Locale = i == 4 ? "fa" : "en", Eyebrow = i == 4 ? "انتخاب‌های تازه" : "A marketplace with a point of view",
                Title = i switch { 0 => "Find the things that feel like you.", 1 => "Good design deserves another life.", 2 => "Meet the makers behind the finds.", 3 => "A little less noise. A lot more meaning.", _ => "چیزهای دوست‌داشتنی را دوباره پیدا کنید." },
                Body = i == 4 ? "کالاهای خاص را از فروشندگان مستقل کشف کنید." : "Discover considered pieces from independent sellers, ready for their next home.",
                ActionLabel = i == 4 ? "دیدن کالاها" : "Explore the collection", ActionUrl = "/search", IsPublished = i == 0,
                UpdatedAtUtc = Epoch.AddDays(340 + i)
            });
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<ApplicationUser> GetOrCreateUser(string email, string displayName, string password, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is not null)
        {
            if (user.Id != Id($"user:{email}"))
                throw new InvalidOperationException($"Demo address {email} belongs to an existing account. Choose a separate database.");
            return user;
        }
        var dateSeed = BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(email)), 0);
        user = new ApplicationUser { Id = Id($"user:{email}"), UserName = email, Email = email, DisplayName = displayName, EmailConfirmed = true, CreatedAtUtc = Epoch.AddDays(dateSeed % 340) };
        Ensure(await users.CreateAsync(user, password));
        return user;
    }

    private async Task EnsureRole(ApplicationUser user, string role)
    {
        if (!await users.IsInRoleAsync(user, role)) Ensure(await users.AddToRoleAsync(user, role));
    }

    private async Task<CatalogCategory> GetOrCreateCategory(string name, Guid? parentId, int sortOrder, string? explicitSlug = null)
    {
        var slug = explicitSlug ?? Slug(name);
        var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == slug);
        if (category is not null) return category;
        category = new CatalogCategory { Id = Id($"category:{slug}"), ParentId = parentId, Name = name, Slug = slug, SortOrder = sortOrder, IsActive = true };
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        return category;
    }

    private static Guid Id(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes("Mimuk:demo:" + value))[..16]);
    private static string Slug(string value) => string.Join('-', value.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description)));
    }

    private static readonly string[] StoreNames = ["Northline Studio", "Still & Found", "Morrow Objects", "Common Thread", "Second Season", "Field Notes Supply", "Good Form", "Sunday Archive", "Little Workshop", "Open Shelf", "Soft Focus", "Forma House", "Old Pine Goods", "Bright Side Finds", "The Useful Edit", "Studio 17", "Kindred Market", "Blue Hour Objects", "New Chapter", "Everyday Heirloom"];
    private static readonly string[] StoreDescriptions = ["Thoughtful pieces, chosen for lasting use.", "A small independent shop with a soft spot for well made things.", "Pre-loved finds, carefully checked and packed with care.", "Useful design and warm everyday objects."];
}
