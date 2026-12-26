using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Messaging;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    private readonly Guid shopper = Guid.NewGuid(), owner = Guid.NewGuid(), stranger = Guid.NewGuid();
    private readonly ChatNotifications bus = new();
    private MessagingService Chat(MimukDbContext db, Guid id, int limit = 30) =>
        new(db, new Buyer(id), bus, Options.Create(new MessagingOptions { MessagesPerMinute = limit }));

    private async Task<Guid> ChatSeed(MimukDbContext db)
    {
        await db.Database.MigrateAsync();
        var listing = new Listing
        {
            Category = new CatalogCategory { Name = "Home", Slug = "home" },
            Seller = new SellerProfile { User = new ApplicationUser { Id = owner }, Status = SellerStatus.Approved, StoreName = "Studio" },
            Title = "Lamp", Price = 28, Status = ListingStatus.Published
        };
        db.AddRange(listing, new ApplicationUser { Id = shopper, DisplayName = "Sky" }, new ApplicationUser { Id = stranger });
        await db.SaveChangesAsync();
        return listing.Id;
    }

    [PostgresFact]
    public async Task Chat_concurrent_attempts_and_read_cursors()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var item = await ChatSeed(db);
        var buyer = Chat(db, shopper);
        var seller = Chat(db, owner);
        Assert.Equal(Guid.Empty, (await buyer.OpenAsync(item, true))!.Id);
        Assert.Empty(await seller.InboxAsync());
        var attempt = Guid.NewGuid();
        var ids = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            buyer.SendAsync(item, owner, Guid.Empty, i < 4 ? attempt : Guid.NewGuid(), "سلام 12")));
        var id = Assert.Single(ids.Distinct());
        Assert.Equal(3, await seller.UnreadAsync());
        Assert.Equal(3, Assert.Single(await seller.InboxAsync("sky", true, item)).Unread);
        var messages = await seller.HistoryAsync(id);
        await seller.ReadAsync(id, messages.Last().Id);
        await seller.ReadAsync(id, messages.First().Id);
        Assert.Empty(await seller.InboxAsync(unread: true));
        Assert.Equal(messages.Last().Id, (await buyer.OpenAsync(id))!.Seen);
        await Chat(db, stranger).SendAsync(item, owner, Guid.Empty, Guid.NewGuid(), "Other");
        Assert.Equal(2, (await seller.InboxAsync()).Count);
        Assert.Equal("Other", (await seller.InboxAsync())[0].Preview);
    }

    [PostgresFact]
    public async Task Chat_privacy_abuse_and_limits()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var item = await ChatSeed(db);
        var buyer = Chat(db, shopper, 1);
        var seller = Chat(db, owner);
        var outsider = Chat(db, stranger);
        foreach (var bad in new[] { " ", "\0", "\u200b", new string('A', 2001) })
            await Assert.ThrowsAsync<DomainRuleException>(() => buyer.SendAsync(item, owner, default, Guid.NewGuid(), bad));
        await Assert.ThrowsAsync<DomainRuleException>(() => seller.SendAsync(item, owner, default, Guid.NewGuid(), "self"));
        var id = await buyer.SendAsync(item, owner, default, Guid.NewGuid(), "test");
        await Assert.ThrowsAsync<ChatRateException>(() => buyer.SendAsync(item, owner, id, Guid.NewGuid(), "more"));
        Assert.Null(await outsider.OpenAsync(id));
        Assert.Empty(await outsider.HistoryAsync(id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => outsider.SendAsync(item, owner, id, Guid.NewGuid(), "test"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => outsider.ModerateAsync(id, null));
        await seller.ModerateAsync(id, null);
        await seller.ModerateAsync(id, null);
        Assert.Single(await db.Set<ChatReport>().ToListAsync());
        Assert.False((await buyer.OpenAsync(id))!.Reported);
        await buyer.ModerateAsync(id, true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => seller.SendAsync(item, shopper, id, Guid.NewGuid(), "test"));
        await buyer.ModerateAsync(id, false);
        await seller.SendAsync(item, shopper, id, Guid.NewGuid(), "ok");
    }

    [PostgresFact]
    public async Task Chat_lifecycle_retains_public_snapshot_and_original_participants()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var item = await ChatSeed(db);
        var buyer = Chat(db, shopper);
        var id = await buyer.SendAsync(item, owner, default, Guid.NewGuid(), "test");
        foreach (var status in Enum.GetValues<ListingStatus>().Except([ListingStatus.Published]))
        {
            await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, status).SetProperty(l => l.Title, "private"));
            Assert.Equal("Lamp", (await buyer.OpenAsync(id))!.Title);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Chat(db, stranger).SendAsync(item, owner, default, Guid.NewGuid(), "new"));
            Task<Guid> Send() => buyer.SendAsync(item, owner, id, Guid.NewGuid(), "follow up");
            if (status is ListingStatus.Reserved or ListingStatus.Sold) await Send();
            else await Assert.ThrowsAsync<UnauthorizedAccessException>(Send);
        }
        await db.Sellers.ExecuteUpdateAsync(s => s.SetProperty(x => x.UserId, stranger));
        Assert.Null(await Chat(db, stranger).OpenAsync(id));
        Assert.Equal(3, (await Chat(db, owner).HistoryAsync(id)).Count);
    }

    [PostgresFact]
    public async Task Chat_inbox_and_history_pages_at_volume()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var item = await ChatSeed(db);
        var seller = Chat(db, owner);
        for (var i = 0; i < 1000; i++)
        {
            var user = new ApplicationUser { Id = Guid.NewGuid(), DisplayName = $"Shopper {i}" };
            db.Add(new Conversation { ListingId = item, Buyer = user, SellerId = owner, Title = "Lamp",
                Store = "Studio", Currency = "EUR", Preview = "Can we meet tomorrow?", UpdatedUtc = DateTimeOffset.UtcNow });
        }
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO chat_messages ("ConversationId","SenderId","Attempt","SentUtc","Body")
            SELECT c."Id", CASE WHEN i%2=0 THEN c."BuyerId" ELSE c."SellerId" END,
                gen_random_uuid(), now() - (100-i)*interval '1 minute', 'Can we meet tomorrow?'
            FROM conversations c CROSS JOIN generate_series(1,100) i ORDER BY i,c."Id";
            UPDATE conversations c SET "Latest"=m.last_id, "SellerRead"=m.last_id-3000
            FROM (SELECT "ConversationId",max("Id") last_id FROM chat_messages GROUP BY 1) m
            WHERE c."Id"=m."ConversationId";
            ANALYZE chat_messages;
            ANALYZE conversations;
            """);
        var first = await seller.InboxAsync();
        Assert.Equal(30, first.Count);
        Assert.Empty(first.Intersect(await seller.InboxAsync(before: first.Last().Latest)));
        var id = first[0].Id;
        var newest = await seller.HistoryAsync(id);
        var older = await seller.HistoryAsync(id, newest[0].Id);
        Assert.Equal(30, older.Count);
        Assert.True(older[^1].Id < newest[0].Id);
        Assert.Equal(newest.Select(m => m.Id), (await seller.HistoryAsync(id, after: older[^1].Id)).Select(m => m.Id));

        var log = Environment.GetEnvironmentVariable("MIMUK_CHAT_TIMINGS");
        if (string.IsNullOrEmpty(log)) return;
        async Task<string> Measure(string label, Func<Task> query)
        {
            await query();
            var samples = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                await query();
                samples.Add(timer.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            return $"{label} median {(samples[19]+samples[20])/2:F2} ms, p95 {samples[37]:F2} ms";
        }
        await File.WriteAllLinesAsync(log, [
            await Measure("Inbox", () => seller.InboxAsync()),
            await Measure("History", () => seller.HistoryAsync(id)),
            await Measure("Unread badge", () => seller.UnreadAsync()) ]);
    }
}
