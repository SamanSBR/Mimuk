using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Orders;

namespace Mimuk.Web.Modules.Community;

public sealed record Favorite(Guid UserId, Guid ListingId, DateTimeOffset CreatedUtc);
public sealed record SavedSearch(Guid Id, Guid UserId, string Name, string Url);
public sealed record Review(Guid OrderId, int Stars, string Body, DateTimeOffset CreatedUtc);
public sealed record Notice(long Id, Guid UserId, string Kind, Guid Resource, DateTimeOffset CreatedUtc, bool Read);

internal static class Community
{
    internal static void Configure(ModelBuilder builder)
    {
        var favorites = builder.Entity<Favorite>().ToTable("favorites");
        favorites.HasKey(x => new { x.UserId, x.ListingId });
        favorites.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
        favorites.HasOne<Listing>().WithMany().HasForeignKey(x => x.ListingId);

        var searches = builder.Entity<SavedSearch>().ToTable("saved_searches");
        searches.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
        searches.Property(x => x.Name).HasMaxLength(180);
        searches.HasIndex(x => new { x.UserId, x.Url }).IsUnique();

        var reviews = builder.Entity<Review>().ToTable("seller_reviews",
            t => t.HasCheckConstraint("review_stars", "\"Stars\" BETWEEN 1 AND 5"));
        reviews.HasKey(x => x.OrderId);
        reviews.HasOne<MarketplaceOrder>().WithOne().HasForeignKey<Review>(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        reviews.Property(x => x.Body).HasMaxLength(1000);

        var notices = builder.Entity<Notice>().ToTable("notifications");
        notices.HasIndex(x => new { x.UserId, x.Id });
        notices.HasIndex(x => new { x.UserId, x.Read });
    }
}
