using System.Data;
using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Media;
using Mimuk.Web.Modules.Orders;
using static Mimuk.Web.Modules.Discovery.DiscoveryText;

namespace Mimuk.Web.Modules.Discovery;

public sealed record DiscoveryRequest(string? Query = null, string? Category = null, string? Condition = null,
    decimal? Minimum = null, decimal? Maximum = null, string? Currency = null, bool Photos = false,
    int Days = 0, string? Sort = null, int Page = 1, bool InvalidPrice = false);

public sealed record DiscoveryCategory(Guid Id, Guid? ParentId, string Slug, string Name);
public sealed record DiscoveryCard(Guid Id, string Title, string Condition, decimal Price,
    string Currency, string SellerName, Guid? Cover);
public sealed record DiscoveryPage(int Count, int Page, List<DiscoveryCard> Cards,
    List<DiscoveryCategory> Categories, List<string> Conditions, List<string> Currencies);
public sealed record DiscoverySuggestion(string Label, string? Category);

internal static class CardProjection
{
    internal static IQueryable<DiscoveryCard> Cards(this IQueryable<Listing> items, MimukDbContext db) =>
        items.Select(item => new DiscoveryCard(item.Id, item.Title, item.Condition, item.Price,
                item.Currency, item.Seller!.StoreName,
                db.ListingMedia.Where(m => m.ListingId == item.Id &&
                    m.Asset.Status == MediaStatus.Approved && m.Asset.OwnerId == item.Seller!.UserId)
                    .OrderByDescending(m => m.IsCover).ThenBy(m => m.Position)
                    .Select(m => (Guid?)m.AssetId).FirstOrDefault()));
}

public sealed class DiscoveryService(MimukDbContext db, TimeProvider clock)
{
    public const int PageSize = 24;
    private IQueryable<Listing> Public => MarketplaceService.AvailableListings(db).AsNoTracking();

    public async Task<DiscoveryPage> SearchAsync(DiscoveryRequest request, CancellationToken token = default)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var categories = await CategoriesAsync(token);
        var options = await PriceAndConditionOptionsAsync(token);
        var query = Public;

        if (request.InvalidPrice) query = query.Where(_ => false);
        if (!string.IsNullOrEmpty(request.Category))
        {
            var selected = categories.FirstOrDefault(x => x.Slug == request.Category);
            var ids = selected is null ? [] : Descendants(selected.Id, categories);
            query = query.Where(x => ids.Contains(x.CategoryId));
        }
        if (!string.IsNullOrEmpty(request.Condition))
            query = query.Where(x => x.Condition == request.Condition);
        if (!string.IsNullOrEmpty(request.Currency) || request.Minimum.HasValue || request.Maximum.HasValue ||
            request.Sort is "price-low" or "price-high")
        {
            var currency = string.IsNullOrEmpty(request.Currency) ? "EUR" : request.Currency;
            query = query.Where(x => x.Currency == currency);
        }
        if (request.Minimum is >= 0)
            query = query.Where(x => x.Price >= request.Minimum);
        if (request.Maximum is >= 0)
            query = query.Where(x => x.Price <= request.Maximum);
        if (request.Days is 1 or 7 or 30 or 90)
        {
            var cutoff = clock.GetUtcNow().AddDays(-request.Days);
            query = query.Where(x => x.PublishedAtUtc >= cutoff);
        }
        if (request.Photos)
            query = query.Where(x => db.ListingMedia.Any(m => m.ListingId == x.Id &&
                m.Asset.Status == MediaStatus.Approved && m.Asset.OwnerId == x.Seller!.UserId));

        var phrase = Phrase(request.Query);
        var ranked = query.Select(x => new Ranked { Listing = x, Literal = 0, Weight = 0 });
        foreach (var term in phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct())
        {
            var partial = "%" + term + "%";
            var whole = "% " + term + " %";
            var categoryIds = CategoryMatches(categories, term);
            var allowTypo = term.Length >= 4 && !term.Any(char.IsDigit);
            if (categoryIds.Length != 0)
                ranked = ranked.Where(r => categoryIds.Contains(r.Listing.CategoryId)
                    || EF.Functions.Like(NormalizeIndexed(r.Listing.Title), partial)
                    || EF.Functions.Like(NormalizeIndexed(r.Listing.Description), partial)
                    || (allowTypo && EF.Functions.TrigramsAreStrictWordSimilar(term, NormalizeIndexed(r.Listing.Title))));
            else
                ranked = ranked.Where(r => EF.Functions.Like(NormalizeIndexed(r.Listing.Title), partial)
                    || EF.Functions.Like(NormalizeIndexed(r.Listing.Description), partial)
                    || (allowTypo && EF.Functions.TrigramsAreStrictWordSimilar(term, NormalizeIndexed(r.Listing.Title))));

            ranked = ranked.Select(r => new Ranked { Listing = r.Listing,
                Literal = r.Literal + (EF.Functions.Like(NormalizeIndexed(r.Listing.Title), partial)
                    || EF.Functions.Like(NormalizeIndexed(r.Listing.Description), partial)
                    || categoryIds.Contains(r.Listing.CategoryId) ? 1 : 0),
                Weight = r.Weight + (EF.Functions.Like(" " + NormalizeIndexed(r.Listing.Title) + " ", whole) ? 8
                    : EF.Functions.Like(NormalizeIndexed(r.Listing.Title), partial) ? 4
                    : categoryIds.Contains(r.Listing.CategoryId) ? 2
                    : EF.Functions.Like(NormalizeIndexed(r.Listing.Description), partial) ? 1 : 0) });
        }

        var count = await ranked.CountAsync(token);
        var page = Math.Clamp(request.Page, 1, Math.Max(1, (count - 1) / PageSize + 1));
        var titlePhrase = "% " + phrase + " %";
        var titlePrefix = phrase + "%";
        var sorted = request.Sort switch
        {
            "price-low" => ranked.OrderBy(r => r.Listing.Price),
            "price-high" => ranked.OrderByDescending(r => r.Listing.Price),
            "newest" => ranked.OrderByDescending(r => r.Listing.PublishedAtUtc ?? r.Listing.CreatedAtUtc),
            _ when phrase.Length != 0 => ranked.OrderByDescending(r => NormalizeIndexed(r.Listing.Title) == phrase)
                .ThenByDescending(r => EF.Functions.Like(" " + NormalizeIndexed(r.Listing.Title) + " ", titlePhrase))
                .ThenByDescending(r => r.Literal)
                .ThenByDescending(r => EF.Functions.Like(NormalizeIndexed(r.Listing.Title), titlePrefix))
                .ThenByDescending(r => r.Weight),
            _ => ranked.OrderByDescending(r => r.Listing.PublishedAtUtc ?? r.Listing.CreatedAtUtc)
        };
        var cards = await sorted.ThenByDescending(r => r.Listing.PublishedAtUtc ?? r.Listing.CreatedAtUtc)
            .ThenBy(r => r.Listing.Id).Skip((page - 1) * PageSize).Take(PageSize)
            .Select(r => r.Listing).Cards(db)
            .ToListAsync(token);
        await snapshot.CommitAsync(token);

        return new DiscoveryPage(count, page, cards, categories,
            options.Select(x => x.Condition).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Order().ToList(),
            options.Select(x => x.Currency).Distinct().Order().ToList());
    }

    public async Task<List<DiscoverySuggestion>> SuggestAsync(string? input, CancellationToken token = default)
    {
        var phrase = Phrase(input);
        if (phrase.Length < 2) return [];
        var pattern = "%" + phrase + "%";
        var prefix = phrase + "%";
        // Materialize the indexed match once. With small seller tables PostgreSQL can
        // otherwise choose a nested loop that repeats the same trigram scan per seller.
        var candidates = db.Database.SqlQuery<Guid>($"""
            WITH matches AS MATERIALIZED (
                SELECT "Id" FROM listings WHERE "Status" = 2 AND mimuk_discovery_normalize("Title") LIKE {pattern}
            )
            SELECT "Id" AS "Value" FROM matches
            """);
        var titles = await Public.Where(x => candidates.Contains(x.Id))
            .Select(x => x.Title).Distinct()
            .OrderByDescending(x => EF.Functions.Like(NormalizeIndexed(x), prefix)).ThenBy(x => x)
            .Take(6).ToListAsync(token);
        var categories = await CategoriesAsync(token);
        return titles.Select(x => new DiscoverySuggestion(x, null))
            .Concat(categories.Where(x => CategoryContains(x, phrase)).Take(4)
                .Select(x => new DiscoverySuggestion(x.Name, x.Slug))).ToList();
    }

    private Task<List<FacetPair>> PriceAndConditionOptionsAsync(CancellationToken token)
    {
        // Walk distinct published keys in index order instead of aggregating every listing.
        // The public query is still authoritative for each candidate key.
        var keys = db.Database.SqlQueryRaw<FacetPair>("""
            WITH RECURSIVE keys AS (
                (SELECT "Condition", "Currency" FROM listings WHERE "Status" = 2
                 ORDER BY "Condition", "Currency" LIMIT 1)
                UNION ALL
                SELECT next."Condition", next."Currency" FROM keys AS previous
                CROSS JOIN LATERAL (
                    SELECT "Condition", "Currency" FROM listings
                    WHERE "Status" = 2 AND ("Condition", "Currency") > (previous."Condition", previous."Currency")
                    ORDER BY "Condition", "Currency" LIMIT 1
                ) AS next
            )
            SELECT "Condition", "Currency" FROM keys ORDER BY "Condition", "Currency"
            """);
        var publicListings = Public;
        return keys.Where(key => publicListings.Where(x => x.Condition == key.Condition && x.Currency == key.Currency)
            .Select(x => (Guid?)x.Id).FirstOrDefault() != null).Take(100).ToListAsync(token);
    }

    private sealed class FacetPair
    {
        public string Condition { get; set; } = "";
        public string Currency { get; set; } = "";
    }

    private async Task<List<DiscoveryCategory>> CategoriesAsync(CancellationToken token)
    {
        var publicListings = Public;
        var categories = await db.Categories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Name).ThenBy(x => x.Id).Select(x => new
            {
                Category = new DiscoveryCategory(x.Id, x.ParentId, x.Slug, x.Name),
                Occupied = publicListings.Where(l => l.CategoryId == x.Id).Select(l => (Guid?)l.Id).FirstOrDefault() != null
            }).ToListAsync(token);

        var publicIds = categories.Where(x => x.Occupied).Select(x => x.Category.Id).ToHashSet();
        var byId = categories.ToDictionary(x => x.Category.Id, x => x.Category);
        foreach (var id in publicIds.ToArray())
        {
            var current = byId[id];
            while (current.ParentId is Guid parent && byId.TryGetValue(parent, out current) && publicIds.Add(parent)) { }
        }
        return categories.Where(x => publicIds.Contains(x.Category.Id)).Select(x => x.Category).ToList();
    }

    private static Guid[] CategoryMatches(List<DiscoveryCategory> categories, string term) =>
        categories.Where(x => CategoryContains(x, term)).SelectMany(x => Descendants(x.Id, categories)).Distinct().ToArray();

    private static bool CategoryContains(DiscoveryCategory category, string query) =>
        Normalize(category.Name).Contains(query, StringComparison.Ordinal) ||
        Normalize(category.Slug).Contains(query, StringComparison.Ordinal);

    private static Guid[] Descendants(Guid root, List<DiscoveryCategory> categories)
    {
        var children = categories.ToLookup(x => x.ParentId);
        var found = new HashSet<Guid> { root };
        var pending = new Queue<Guid>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var id))
            foreach (var child in children[id])
                if (found.Add(child.Id)) pending.Enqueue(child.Id);
        return found.ToArray();
    }

    private static string Phrase(string? input) => string.Join(' ', Normalize(
        input is { Length: > 180 } ? input[..(char.IsHighSurrogate(input[179]) ? 179 : 180)] : input)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(12));

    private sealed class Ranked
    {
        public required Listing Listing { get; init; }
        public int Literal { get; init; }
        public int Weight { get; init; }
    }
}
