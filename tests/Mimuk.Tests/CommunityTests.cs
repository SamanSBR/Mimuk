using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Community;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Sellers;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task Saved_items_are_private_idempotent_and_hide_unavailable_details()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var id = await ChatSeed(db);
        var mine = new SavedService(db, new Buyer(shopper));
        var other = new SavedService(db, new Buyer(stranger));
        await Task.WhenAll(mine.SetFavoriteAsync(id,true), mine.SetFavoriteAsync(id,true));
        await other.SetFavoriteAsync(id,false);
        Assert.Empty(await other.FavoritesAsync());
        Assert.Equal("Lamp", Assert.Single(await mine.FavoritesAsync()).Listing!.Title);
        await db.Listings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ListingStatus.Archived));
        Assert.Null(Assert.Single(await mine.FavoritesAsync()).Listing);
        await mine.SetFavoriteAsync(id,false);
        await Assert.ThrowsAsync<DomainRuleException>(() => mine.SetFavoriteAsync(id,true));
        const string url = "/search?q=lamp&min=1&sort=newest";
        await mine.SaveAsync("Lamp",url);
        await mine.SaveAsync("Again",url);
        var saved = Assert.Single(await mine.SearchesAsync());
        await other.ChangeAsync(saved.Id,"Private");
        await other.ChangeAsync(saved.Id,null);
        Assert.Empty(await other.SearchesAsync());
        Assert.Equal(saved,Assert.Single(await mine.SearchesAsync()));
        await mine.ChangeAsync(saved.Id,"Lights");
        Assert.Equal(saved with { Name = "Lights" },Assert.Single(await mine.SearchesAsync()));
        await mine.ChangeAsync(saved.Id,null);
        Assert.Empty(await mine.SearchesAsync());
        await Assert.ThrowsAsync<DomainRuleException>(() => mine.SaveAsync("Unsafe","//example.org"));
    }

    [PostgresFact]
    public async Task Verified_review_requires_original_buyer_acceptance_and_payment_evidence()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        Assert.False(await p.BuyerService.SubmitReviewAsync(p.Id,5,"Too soon"));
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        Assert.False(await p.SellerService.SubmitReviewAsync(p.Id,5,"Self review"));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.SubmitReviewAsync(p.Id,6,"Invalid"));
        var results = await Task.WhenAll(Enumerable.Range(0,4).Select(_ => p.BuyerService.SubmitReviewAsync(p.Id,4,"Good")));
        Assert.Single(results, x => x);
        var seller = await db.Sellers.AsNoTracking().SingleAsync();
        var service = new SellerService(db,new Buyer(p.BuyerId));
        Assert.Equal("Good", Assert.Single((await service.PublicAsync(seller.Id))!.Reviews).Body);
        Assert.Single(await db.Set<Notice>().Where(x => x.UserId == p.SellerUserId && x.Kind == "review").ToListAsync());
        await db.Sellers.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status,SellerStatus.Suspended));
        Assert.Null(await service.PublicAsync(seller.Id));
    }

    [PostgresFact]
    public async Task Read_state_is_private_and_message_retries_notify_once()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var id = await ChatSeed(db);
        var recipient = new NotificationService(db,new Buyer(owner),bus);
        var other = new NotificationService(db,new Buyer(stranger),bus);
        var attempt = Guid.NewGuid();
        var chat = Chat(db,shopper);
        await Task.WhenAll(Enumerable.Range(0,3).Select(_ => chat.SendAsync(id,owner,default,attempt,"Hello")));
        var notice = Assert.Single(await recipient.HistoryAsync(10));
        Assert.Empty(await other.HistoryAsync(10));
        await other.ReadAsync(notice.Id);
        await other.ReadAsync();
        Assert.Equal(1,await recipient.UnreadAsync());
        await recipient.ReadAsync(notice.Id);
        Assert.Equal(0,await recipient.UnreadAsync());
        Assert.True(Assert.Single(await recipient.HistoryAsync(10)).Read);
    }

    [PostgresFact]
    public async Task Partial_drafts_remain_private_until_complete_and_moderated()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await ChatSeed(db);
        var service = new ListingService(db,new Buyer(owner));
        var draft = await service.SaveDraftAsync(new Listing { Title="Draft", CategoryId=(await db.Categories.SingleAsync()).Id });
        await Assert.ThrowsAsync<DomainRuleException>(() => service.ManageAsync(draft.Id,"submit"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => new ListingService(db,new Buyer(stranger))
            .UpdateAsync(draft.Id,"Other","","",0,draft.CategoryId,false));
        await service.UpdateAsync(draft.Id,"Updated","","",0,draft.CategoryId,false);
        Assert.Equal(ListingStatus.Draft, draft.Status);
        await service.UpdateAsync(draft.Id,"Updated","Description","New",12,draft.CategoryId,true);
        Assert.Equal(ListingStatus.PendingReview, draft.Status);
        await new ListingService(db,new MediaActor(stranger,true)).ReviewAsync(draft.Id,false,"Clarify");
        var notice = Assert.Single(await db.Set<Notice>().ToListAsync());
        Assert.Equal(owner,notice.UserId);
        Assert.Equal("rejected",notice.Kind);
    }

    [PostgresFact]
    public async Task Dispute_updates_reach_the_correct_participants_once()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        var dispute = await p.BuyerService.OpenDisputeAsync(p.Id, DisputeReason.Damaged, "Cracked on arrival");
        await p.BuyerService.OpenDisputeAsync(p.Id, DisputeReason.Damaged, "Cracked on arrival");
        await p.SellerService.SubmitSellerDisputeResponseAsync(dispute.Id, "Please check the packaging.");
        var admin = new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(), p.Clock);
        await admin.ResolveDisputeAsync(dispute.Id, false, "Buyer confirmed replacement.");
        var buyer = await new NotificationService(db,new Buyer(p.BuyerId),bus).HistoryAsync(10);
        var seller = await new NotificationService(db,new Buyer(p.SellerUserId),bus).HistoryAsync(10);
        Assert.Equal(["dispute-4","reply","order-1"], buyer.Select(n => n.Kind));
        Assert.Equal(["sale-dispute-4","sale-dispute-0","sale-1"], seller.Select(n => n.Kind));
        Assert.All(buyer.Concat(seller), n => Assert.Equal(p.Id,n.Resource));
    }

    [PostgresFact]
    public async Task Missing_financial_evidence_blocks_a_review_even_when_completed()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        var p = await PaidAsync(db);
        await p.SellerService.RecordDeliveryAsync(p.Id);
        await p.BuyerService.AcceptDeliveryAsync(p.Id);
        await db.FinancialEvents.Where(e => e.EventType == FinancialEvent.PaymentConfirmed).ExecuteDeleteAsync();
        await Assert.ThrowsAsync<DomainRuleException>(() => p.BuyerService.SubmitReviewAsync(p.Id,4,"Cannot verify"));
        Assert.Empty(await db.Set<Review>().ToListAsync());
    }
}
