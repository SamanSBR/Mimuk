using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Discovery;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Community;

public sealed class SavedService(MimukDbContext context, IActorContext actor)
{
    public async Task<HashSet<Guid>> FavoriteIdsAsync(Guid[] ids)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await db.Set<Favorite>().Where(x => x.UserId == me && ids.Contains(x.ListingId))
            .Select(x => x.ListingId).ToHashSetAsync();
    }

    public async Task<bool> IsFavoriteAsync(Guid id)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await db.Set<Favorite>().AnyAsync(x => x.UserId == me && x.ListingId == id);
    }

    public async Task SetFavoriteAsync(Guid id, bool save)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        if (!save)
        {
            await db.Set<Favorite>().Where(x => x.UserId == me && x.ListingId == id).ExecuteDeleteAsync();
            return;
        }
        if (!await MarketplaceService.AvailableListings(db).AnyAsync(x => x.Id == id))
            throw new DomainRuleException("Listing unavailable.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO favorites ("UserId","ListingId","CreatedUtc") VALUES ({me},{id},now()) ON CONFLICT DO NOTHING
            """);
    }

    public async Task<List<(Guid Id, DiscoveryCard? Listing)>> FavoritesAsync()
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        var ids = await db.Set<Favorite>().Where(x => x.UserId == me)
            .OrderByDescending(x => x.CreatedUtc).Select(x => x.ListingId).ToListAsync();
        var available = await MarketplaceService.AvailableListings(db).AsNoTracking()
            .Where(x => ids.Contains(x.Id)).Cards(db).ToDictionaryAsync(x => x.Id);
        return ids.Select(id => (id, available.GetValueOrDefault(id))).ToList();
    }

    public async Task<List<SavedSearch>> SearchesAsync()
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await db.Set<SavedSearch>().Where(x => x.UserId == me).OrderBy(x => x.Name).ToListAsync();
    }

    public async Task SaveAsync(string name, string url)
    {
        var me = await actor.GetUserIdAsync();
        if ((url != "/search" && !url.StartsWith("/search?", StringComparison.Ordinal)) ||
            System.Text.Encoding.UTF8.GetByteCount(url) > 2400 || name.Trim().Length is < 1 or > 180)
            throw new DomainRuleException("Invalid search.");
        await using var db = context.CreateUnitOfWork();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO saved_searches ("Id","UserId","Name","Url")
            VALUES ({Guid.NewGuid()},{me},{name.Trim()},{url}) ON CONFLICT DO NOTHING
            """);
    }

    public async Task ChangeAsync(Guid id, string? name)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        var row = db.Set<SavedSearch>().Where(x => x.UserId == me && x.Id == id);
        if (name is null) await row.ExecuteDeleteAsync();
        else if (name.Trim().Length is > 0 and <= 180)
            await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, name.Trim()));
        else throw new DomainRuleException("Invalid name.");
    }
}
