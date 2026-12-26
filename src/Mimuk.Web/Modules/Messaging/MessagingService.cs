using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Media;

namespace Mimuk.Web.Modules.Messaging;

public sealed class MessagingOptions
{
    public int MessagesPerMinute { get; set; } = 30;
}

public sealed record ThreadInfo(Guid Id, Guid ListingId, Guid Other, string Name, string Title,
    decimal Price, string Currency, ListingStatus? Status, Guid? Thumb, string Preview, long Latest,
    int Unread, long Seen, bool Blocked, bool BlockedByMe, bool Reported)
{
    public bool Writable => !Blocked && Status is ListingStatus.Published or ListingStatus.Reserved or ListingStatus.Sold;
}

public sealed class MessagingService(MimukDbContext root, IActorContext actor, ChatNotifications notifications,
    IOptions<MessagingOptions> options)
{
    public const int PageSize = 30;

    private static IQueryable<Conversation> Mine(MimukDbContext db, Guid me) =>
        db.Set<Conversation>().Where(c => c.BuyerId == me || c.SellerId == me);

    private static IQueryable<ThreadInfo> Project(MimukDbContext db, IQueryable<Conversation> source, Guid me) =>
        from c in source
        let buying = c.BuyerId == me
        let other = buying ? c.SellerId : c.BuyerId
        let current = c.Listing.Seller!.UserId == c.SellerId && c.Listing.Seller.Status == SellerStatus.Approved
        let published = current && c.Listing.Status == ListingStatus.Published
        let cursor = buying ? c.BuyerRead : c.SellerRead
        select new ThreadInfo(c.Id, c.ListingId, other, buying ? c.Store : c.Buyer.DisplayName,
            published ? c.Listing.Title : c.Title, published ? c.Listing.Price : c.Price,
            published ? c.Listing.Currency : c.Currency,
            published || (current && (c.Listing.Status == ListingStatus.Reserved || c.Listing.Status == ListingStatus.Sold))
                ? c.Listing.Status : null,
            published ? db.ListingMedia.Where(m => m.ListingId == c.ListingId && m.Asset.OwnerId == c.SellerId &&
                m.Asset.Status == MediaStatus.Approved).OrderByDescending(m => m.IsCover).ThenBy(m => m.Position)
                .Select(m => (Guid?)m.AssetId).FirstOrDefault() : null,
            c.Preview, c.Latest, c.Messages.Count(m => m.Id > cursor && m.SenderId != me),
            buying ? c.SellerRead : c.BuyerRead,
            db.Set<ChatBlock>().Any(b => (b.UserId == me && b.OtherId == other) || (b.UserId == other && b.OtherId == me)),
            db.Set<ChatBlock>().Any(b => b.UserId == me && b.OtherId == other),
            db.Set<ChatReport>().Any(r => r.ConversationId == c.Id && r.ReporterId == me));

    public async Task<int> UnreadAsync()
    {
        var me = await actor.GetUserIdAsync();
        await using var db = root.CreateUnitOfWork();
        return await Mine(db, me).SelectMany(c => c.Messages.Where(m => m.SenderId != me &&
            m.Id > (c.BuyerId == me ? c.BuyerRead : c.SellerRead))).CountAsync();
    }

    public async Task<List<ThreadInfo>> InboxAsync(string search = "", bool unread = false, Guid? listing = null, long before = long.MaxValue)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = root.CreateUnitOfWork();
        var rows = Mine(db, me).Where(c => c.Latest < before);
        if (listing.HasValue) rows = rows.Where(c => c.ListingId == listing);
        if (unread) rows = rows.Where(c => c.Messages.Any(m => m.SenderId != me &&
            m.Id > (c.BuyerId == me ? c.BuyerRead : c.SellerRead)));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            rows = rows.Where(c => (c.BuyerId == me ? c.Store : c.Buyer.DisplayName).ToLower().Contains(term)
                || c.Title.ToLower().Contains(term) || c.Preview.ToLower().Contains(term)
                || (c.Listing.Status == ListingStatus.Published && c.Listing.Seller!.UserId == c.SellerId &&
                    c.Listing.Seller.Status == SellerStatus.Approved && c.Listing.Title.ToLower().Contains(term)));
        }
        return await Project(db, rows.OrderByDescending(c => c.Latest).Take(PageSize), me).ToListAsync();
    }

    public async Task<ThreadInfo?> OpenAsync(Guid id, bool draft = false)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = root.CreateUnitOfWork();
        var rows = Mine(db, me);
        if (!draft) return await Project(db, rows.Where(c => c.Id == id), me).SingleOrDefaultAsync();
        var item = await db.Listings.Where(l => l.Id == id && l.Status == ListingStatus.Published &&
            l.Seller!.Status == SellerStatus.Approved && l.Seller.UserId != me)
            .Select(l => new { l.Title, l.Price, l.Currency, l.Seller!.UserId, l.Seller.StoreName,
                Thumb = db.ListingMedia.Where(m => m.ListingId == id && m.Asset.OwnerId == l.Seller.UserId &&
                    m.Asset.Status == MediaStatus.Approved).OrderByDescending(m => m.IsCover).ThenBy(m => m.Position)
                    .Select(m => (Guid?)m.AssetId).FirstOrDefault() }).SingleOrDefaultAsync();
        if (item == null) return null;
        var existing = await Project(db, rows.Where(c => c.ListingId == id && c.BuyerId == me &&
            c.SellerId == item.UserId), me).SingleOrDefaultAsync();
        if (existing != null) return existing;
        var blocked = await Blocks(db, me, item.UserId).AnyAsync();
        return new(Guid.Empty, id, item.UserId, item.StoreName, item.Title, item.Price, item.Currency,
            ListingStatus.Published, item.Thumb, "", 0, 0, 0, blocked, false, false);
    }

    public async Task<List<ChatMessage>> HistoryAsync(Guid id, long before = long.MaxValue, long after = 0)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = root.CreateUnitOfWork();
        var query = Mine(db, me).Where(c => c.Id == id).SelectMany(c => c.Messages)
            .Where(m => m.Id < before && m.Id > after);
        var page = await (after == 0 ? query.OrderByDescending(m => m.Id) : query.OrderBy(m => m.Id))
            .AsNoTracking().Take(PageSize).ToListAsync();
        if (after == 0) page.Reverse();
        return page;
    }

    private static IQueryable<ChatBlock> Blocks(MimukDbContext db, Guid me, Guid other) =>
        db.Set<ChatBlock>().Where(b => (b.UserId == me && b.OtherId == other) || (b.UserId == other && b.OtherId == me));

    // Serialize attempts, rate checks and blocks in a stable order across application instances.
    private static async Task LockPair(MimukDbContext db, Guid me, Guid other)
    {
        foreach (var key in new[] { me.GetHashCode(), other.GetHashCode() }.Order())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(3101, {key})");
    }

    public async Task<Guid> SendAsync(Guid listing, Guid other, Guid id, Guid attempt, string body)
    {
        var me = await actor.GetUserIdAsync();
        if (me == other || attempt == Guid.Empty || string.IsNullOrWhiteSpace(body) || body.Length > 2000 ||
            body.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
            !body.Any(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format))
            throw new DomainRuleException("Invalid message.");
        body = body.Trim();
        await using var db = root.CreateUnitOfWork();
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockPair(db, me, other);
        var thread = await Mine(db, me).Where(c => c.ListingId == listing &&
            (c.BuyerId == me ? c.SellerId : c.BuyerId) == other &&
            (id == Guid.Empty ? c.BuyerId == me : c.Id == id)).SingleOrDefaultAsync();
        if (id != Guid.Empty && thread == null) throw new UnauthorizedAccessException();
        var prior = await db.Set<ChatMessage>().SingleOrDefaultAsync(m => m.SenderId == me && m.Attempt == attempt);
        if (prior != null)
        {
            if (prior.ConversationId != thread?.Id || prior.Body != body) throw new DomainRuleException("Attempt already used.");
            return prior.ConversationId;
        }
        var item = await db.Listings.FromSql($"SELECT * FROM listings WHERE \"Id\" = {listing} FOR SHARE")
            .Select(l => new { l.Status, l.Title, l.Price, l.Currency, l.Seller!.UserId, l.Seller.StoreName, SellerStatus = l.Seller.Status })
            .SingleOrDefaultAsync();
        if (item?.SellerStatus != SellerStatus.Approved || item.UserId != (thread?.SellerId ?? other) ||
            (item.Status != ListingStatus.Published && (thread == null || item.Status is not (ListingStatus.Reserved or ListingStatus.Sold))) ||
            await Blocks(db, me, other).AnyAsync() || await db.Users.AnyAsync(u => (u.Id == me || u.Id == other) && u.IsSuspended))
            throw new UnauthorizedAccessException();
        var now = DateTimeOffset.UtcNow;
        var since = now.AddMinutes(-1);
        if (await db.Set<ChatMessage>().CountAsync(m => m.SenderId == me && m.SentUtc > since) >= options.Value.MessagesPerMinute)
            throw new ChatRateException();
        if (thread == null)
        {
            thread = new() { ListingId = listing, SellerId = other, BuyerId = me, Store = item.StoreName,
                Title = item.Title, Price = item.Price, Currency = item.Currency };
            db.Add(thread);
        }
        var message = new ChatMessage { SenderId = me, Attempt = attempt, Body = body, SentUtc = now };
        thread.Messages.Add(message);
        thread.UpdatedUtc = now;
        thread.Preview = string.Concat(body.EnumerateRunes().Take(100));
        await db.SaveChangesAsync();
        thread.Latest = message.Id;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        notifications.Publish(me, other);
        return thread.Id;
    }

    public async Task ReadAsync(Guid id, long through)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = root.CreateUnitOfWork();
        var rows = Mine(db, me).Where(c => c.Id == id && c.Latest >= through &&
            (c.BuyerId == me ? c.BuyerRead : c.SellerRead) < through);
        var other = await rows.Select(c => c.BuyerId == me ? c.SellerId : c.BuyerId).SingleOrDefaultAsync();
        if (other != Guid.Empty && await rows.ExecuteUpdateAsync(s => s
            .SetProperty(c => c.BuyerRead, c => c.BuyerId == me ? through : c.BuyerRead)
            .SetProperty(c => c.SellerRead, c => c.SellerId == me ? through : c.SellerRead)) > 0)
            notifications.Publish(me, other);
    }

    public async Task ModerateAsync(Guid id, bool? block)
    {
        var me = await actor.GetUserIdAsync();
        await using var db = root.CreateUnitOfWork();
        var row = await Mine(db, me).SingleOrDefaultAsync(c => c.Id == id) ?? throw new UnauthorizedAccessException();
        var other = row.BuyerId == me ? row.SellerId : row.BuyerId;
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockPair(db, me, other);
        if (block == null)
        {
            if (!await db.Set<ChatReport>().AnyAsync(r => r.ConversationId == id && r.ReporterId == me))
                db.Add(new ChatReport(id, me, DateTimeOffset.UtcNow));
        }
        else
        {
            var existing = await db.Set<ChatBlock>().FindAsync(me, other);
            if (block.Value && existing == null) db.Add(new ChatBlock(me, other));
            if (!block.Value && existing != null) db.Remove(existing);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        notifications.Publish(me, block == null ? me : other);
    }
}

public sealed class ChatRateException : Exception;
