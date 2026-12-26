using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task Delayed_refund_confirmation_is_reconciled_without_a_second_refund()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-delayed-refund-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(path) { RefundMode = SimulatedRefundMode.DelayedConfirmation };
            var p = await CreateDisputePurchaseAsync(db, provider);
            var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "Please review the transaction outcome.");
            var admin = new MarketplaceService(db, new AdminActor(), provider);
            var pending = await admin.ResolveDisputeAsync(dispute.Id, true, "Start a delayed simulated refund.");
            Assert.Equal(RefundOperationStatus.Unknown, pending!.Status);
            Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
            Assert.Equal(1, await admin.ReconcileRefundsAsync());
            Assert.Equal(0, await admin.ReconcileRefundsAsync());
            Assert.Equal(OrderStatus.Refunded, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
            Assert.Equal(1, await db.RefundOperations.CountAsync(x => x.OrderId == p.Order.Id && x.Status == RefundOperationStatus.Confirmed));
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }

    [PostgresFact]
    public async Task Unknown_refund_is_only_queried_and_is_never_blindly_resubmitted()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-unknown-refund-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(path);
            var p = await CreateDisputePurchaseAsync(db, provider);
            var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "The payment needs provider verification.");
            var unavailable = new SimulatedPaymentProvider(path) { RefundMode = SimulatedRefundMode.TemporarilyUnavailable };
            var admin = new MarketplaceService(db, new AdminActor(), unavailable);
            await Assert.ThrowsAsync<IOException>(() => admin.ResolveDisputeAsync(dispute.Id, true, "Start a simulated refund for review."));
            var operation = await db.RefundOperations.SingleAsync(x => x.OrderId == p.Order.Id);
            Assert.Equal(RefundOperationStatus.Unknown, operation.Status);
            Assert.Equal(ProviderOperationStatus.Unknown,
                (await provider.GetRefundOperationAsync(operation.ProviderIdempotencyKey, CancellationToken.None)).Status);
            Assert.Equal(0, await new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(path)).ReconcileRefundsAsync());
            Assert.Equal(ProviderOperationStatus.Unknown,
                (await provider.GetRefundOperationAsync(operation.ProviderIdempotencyKey, CancellationToken.None)).Status);
            Assert.Equal(1, await db.RefundOperations.CountAsync(x => x.OrderId == p.Order.Id));
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued).ToListAsync());
            Assert.Contains(await db.RefundReconciliationAudits.Where(x => x.RefundOperationId == operation.Id).Select(x => x.Outcome).ToListAsync(), x => x == "ManualReview");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }

    private sealed record DisputePurchase(MimukDbContext Db, Guid BuyerId, Guid SellerUserId,
        MarketplaceOrder Order, MarketplaceService Buyer, MarketplaceService Seller);

    private async Task<DisputePurchase> CreateDisputePurchaseAsync(MimukDbContext db, IPaymentProvider provider)
    {
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var buyerService = new MarketplaceService(db, new Buyer(buyer.Id), provider);
        var order = await buyerService.CreateOrderAsync(listing.Id);
        await buyerService.PayAsync(order.Id, "dispute-payment-" + Guid.NewGuid().ToString("N"));
        var seller = new MarketplaceService(db, new SellerActor(listing.Seller!.UserId), provider);
        return new(db, buyer.Id, listing.Seller.UserId, order, buyerService, seller);
    }

    [PostgresFact]
    public async Task Dispute_ownership_duplicate_creation_and_delivery_and_acceptance_blocks_are_enforced()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var p = await CreateDisputePurchaseAsync(db, new SimulatedPaymentProvider());
        var opened = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.NotReceived, "The item has not arrived.");
        var replay = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "Duplicate submit is safe.");
        Assert.Equal(opened.Id, replay.Id);
        Assert.Single(await db.OrderDisputes.ToListAsync());
        Assert.Equal(p.BuyerId, opened.OpenedByUserId);
        Assert.Equal(TimeSpan.Zero, opened.OpenedAtUtc.Offset);
        Assert.Single(await p.Buyer.BuyerDisputesAsync(p.Order.Id));

        var stranger = new MarketplaceService(db, new Buyer(Guid.NewGuid()), new SimulatedPaymentProvider());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.BuyerDisputesAsync(p.Order.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "Not my order."));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.SubmitSellerDisputeResponseAsync(opened.Id, "Unauthorized response."));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.ResolveDisputeAsync(opened.Id, false, "Unauthorized resolution."));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.Seller.RecordDeliveryAsync(p.Order.Id));
        await Assert.ThrowsAsync<DomainRuleException>(() => p.Buyer.AcceptDeliveryAsync(p.Order.Id));

        await p.Seller.SubmitSellerDisputeResponseAsync(opened.Id, "I handed it to the carrier yesterday.");
        var messages = (await p.Buyer.BuyerDisputesAsync(p.Order.Id)).Single().Messages.OrderBy(x => x.CreatedAtUtc).ToList();
        Assert.Equal(new[] { DisputeMessageRole.Buyer, DisputeMessageRole.Seller }, messages.Select(x => x.Role));
        Assert.All(messages, x => Assert.NotEqual(Guid.Empty, x.ActorUserId));
        Assert.All(messages, x => Assert.Equal(TimeSpan.Zero, x.CreatedAtUtc.Offset));
        Assert.Equal(p.BuyerId, messages[0].ActorUserId);
        Assert.Equal(p.SellerUserId, messages[1].ActorUserId);
    }

    [PostgresFact]
    public async Task Dispute_creation_racing_buyer_acceptance_has_exactly_one_business_outcome()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var p = await CreateDisputePurchaseAsync(db, new SimulatedPaymentProvider());
        await p.Seller.RecordDeliveryAsync(p.Order.Id);
        var results = await Task.WhenAll(
            Capture(() => p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "Please review this order.")),
            Capture(() => p.Buyer.AcceptDeliveryAsync(p.Order.Id)));
        Assert.Single(results, x => x is null);
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id);
        if (order.Status == OrderStatus.Completed)
        {
            Assert.Empty(await db.OrderDisputes.Where(x => x.OrderId == p.Order.Id).ToListAsync());
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.PayoutEligible));
        }
        else
        {
            Assert.Equal(OrderStatus.Delivered, order.Status);
            Assert.Equal(DisputeStatus.Open, order.DisputeStatus);
            Assert.Equal(1, await db.OrderDisputes.CountAsync(x => x.OrderId == p.Order.Id && x.Status == OrderDisputeStatus.Open));
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.PayoutEligible).ToListAsync());
        }
    }

    [PostgresFact]
    public async Task Concurrent_dispute_creation_has_one_active_row_and_concurrent_acceptance_has_one_winner()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var p = await CreateDisputePurchaseAsync(db, new SimulatedPaymentProvider());
        await p.Seller.RecordDeliveryAsync(p.Order.Id);
        var results = await Task.WhenAll(
            p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.NotAsDescribed, "Description is materially wrong."),
            p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Damaged, "The item arrived damaged."));
        Assert.Equal(results[0].Id, results[1].Id);
        Assert.Equal(1, await db.OrderDisputes.CountAsync(x => x.OrderId == p.Order.Id && x.Status == OrderDisputeStatus.Open));
        var outcomes = await Task.WhenAll(Capture(() => p.Buyer.AcceptDeliveryAsync(p.Order.Id)), Capture(() => p.Seller.RecordDeliveryAsync(p.Order.Id)));
        Assert.IsType<DomainRuleException>(outcomes[0]);
        Assert.Null(outcomes[1]); // duplicate delivery is idempotent and does not change order state
        Assert.Equal(OrderStatus.Delivered, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
        Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.PayoutEligible).ToListAsync());
    }

    [PostgresFact]
    public async Task Confirmed_full_refund_preserves_original_payment_and_never_grants_settlement()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-refund-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(path);
            var p = await CreateDisputePurchaseAsync(db, provider);
            var paid = await db.Payments.SingleAsync(x => x.OrderId == p.Order.Id);
            var originalAmount = paid.Amount;
            var originalCurrency = paid.Currency;
            var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Damaged, "The purchased item arrived damaged.");
            await p.Seller.SubmitSellerDisputeResponseAsync(dispute.Id, "I am sorry; the item was damaged in transit.");
            var adminActor = new AdminActor();
            var admin = new MarketplaceService(db, adminActor, provider);

            var refund = await admin.ResolveDisputeAsync(dispute.Id, true, "Evidence supports a full refund.");
            var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id);
            paid = await db.Payments.AsNoTracking().SingleAsync(x => x.OrderId == p.Order.Id);
            var refundEvent = await db.FinancialEvents.SingleAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued);
            Assert.Equal(RefundOperationStatus.Confirmed, refund!.Status);
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Equal(PaymentStatus.Refunded, order.PaymentStatus);
            Assert.Equal(SellerPayoutStatus.NotEligible, order.PayoutStatus);
            Assert.Equal(PaymentStatus.Confirmed, paid.Status);
            Assert.Equal(originalAmount, paid.Amount);
            Assert.Equal(originalCurrency, paid.Currency);
            Assert.Equal(originalAmount, refundEvent.Amount);
            Assert.Equal(originalCurrency, refundEvent.Currency);
            Assert.Equal(await adminActor.GetUserIdAsync(), refundEvent.RecordedByUserId);
            Assert.Equal(await adminActor.GetUserIdAsync(), (await db.OrderDisputes.AsNoTracking().SingleAsync(x => x.Id == dispute.Id)).ResolvedByUserId);
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued));
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.PayoutEligible).ToListAsync());
            Assert.Equal(OrderDisputeStatus.Refunded, (await db.OrderDisputes.SingleAsync(x => x.Id == dispute.Id)).Status);
            Assert.Equal(originalAmount, (await db.RefundOperations.SingleAsync(x => x.OrderId == p.Order.Id)).Amount);
            Assert.Equal(originalCurrency, (await db.RefundOperations.SingleAsync(x => x.OrderId == p.Order.Id)).Currency);
            Assert.Equal(ListingStatus.Sold, (await db.Listings.AsNoTracking().SingleAsync(x => x.Id == p.Order.ListingId)).Status);
            Assert.Equal(0, await admin.ReconcileRefundsAsync());
            var replay = await admin.ResolveDisputeAsync(dispute.Id, true, "Safe duplicate administrator request.");
            Assert.Equal(refund.Id, replay!.Id);
            Assert.Equal(1, await db.RefundOperations.CountAsync(x => x.OrderId == p.Order.Id));
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }

    [PostgresFact]
    public async Task Refund_timeout_after_provider_success_is_reconciled_after_restart_without_duplicate_events()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-refund-{Guid.NewGuid():N}.json");
        try
        {
            var paymentProvider = new SimulatedPaymentProvider(path);
            var p = await CreateDisputePurchaseAsync(db, paymentProvider);
            var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "The transaction needs administrator review.");
            paymentProvider.RefundMode = SimulatedRefundMode.TimeoutAfterProcessing;
            var admin = new MarketplaceService(db, new AdminActor(), paymentProvider);
            await Assert.ThrowsAsync<TimeoutException>(() => admin.ResolveDisputeAsync(dispute.Id, true, "Approve a full refund."));
            Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
            Assert.Equal(PaymentStatus.Confirmed, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).PaymentStatus);
            Assert.Equal(RefundOperationStatus.Unknown, (await db.RefundOperations.SingleAsync(x => x.OrderId == p.Order.Id)).Status);
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued).ToListAsync());

            var restarted = new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(path));
            var concurrent = await Task.WhenAll(restarted.ReconcileRefundsAsync(),
                new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(path)).ReconcileRefundsAsync());
            Assert.InRange(concurrent.Sum(), 1, 2);
            Assert.All(concurrent, count => Assert.InRange(count, 0, 1));
            Assert.Equal(0, await restarted.ReconcileRefundsAsync());
            Assert.Equal(OrderStatus.Refunded, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
            Assert.Equal(1, await db.RefundOperations.CountAsync(x => x.OrderId == p.Order.Id && x.Status == RefundOperationStatus.Confirmed));
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }

    [PostgresFact]
    public async Task Refund_database_rollback_leaves_order_unrefunded_and_retry_reuses_confirmed_provider_operation()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-refund-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(path);
            var p = await CreateDisputePurchaseAsync(db, provider);
            var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.NotReceived, "The item never arrived.");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE financial_events ADD CONSTRAINT fail_test_refund CHECK (\"EventType\" <> 'SimulatedRefundIssued') NOT VALID");
            var admin = new MarketplaceService(db, new AdminActor(), provider);
            await Assert.ThrowsAsync<DbUpdateException>(() => admin.ResolveDisputeAsync(dispute.Id, true, "Approve refund after review."));
            Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
            Assert.Equal(RefundOperationStatus.Pending, (await db.RefundOperations.SingleAsync(x => x.OrderId == p.Order.Id)).Status);
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued).ToListAsync());
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE financial_events DROP CONSTRAINT fail_test_refund");

            var retry = await admin.ResolveDisputeAsync(dispute.Id, true, "Retry the persisted refund intent safely.");
            Assert.Equal(RefundOperationStatus.Confirmed, retry!.Status);
            Assert.Equal(1, await db.RefundOperations.CountAsync(x => x.OrderId == p.Order.Id));
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued));
            Assert.Equal(OrderStatus.Refunded, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }

    [PostgresFact]
    public async Task Dismissal_restores_delivered_order_without_auto_acceptance_and_allows_later_completion()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var p = await CreateDisputePurchaseAsync(db, new SimulatedPaymentProvider());
        await p.Seller.RecordDeliveryAsync(p.Order.Id);
        var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.NotAsDescribed, "The description is inaccurate.");
        var admin = new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider());
        await admin.ResolveDisputeAsync(dispute.Id, false, "Seller provided evidence supporting the listing description.");
        var dismissed = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id);
        Assert.Equal(OrderStatus.Delivered, dismissed.Status);
        Assert.Equal(DeliveryStatus.Delivered, dismissed.DeliveryStatus);
        Assert.Equal(SellerPayoutStatus.NotEligible, dismissed.PayoutStatus);
        Assert.Equal(OrderDisputeStatus.Dismissed, (await db.OrderDisputes.SingleAsync(x => x.Id == dispute.Id)).Status);
        Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued).ToListAsync());

        await p.Buyer.AcceptDeliveryAsync(p.Order.Id);
        Assert.Equal(OrderStatus.Completed, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
        Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.PayoutEligible));
    }

    [PostgresFact]
    public async Task Concurrent_administrator_refund_and_dismissal_cannot_both_resolve_the_same_dispute()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var provider = new SimulatedPaymentProvider();
        var p = await CreateDisputePurchaseAsync(db, provider);
        var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Other, "Please review the transaction.");
        var adminA = new MarketplaceService(db, new AdminActor(), provider);
        var adminB = new MarketplaceService(db, new AdminActor(), provider);
        var outcomes = await Task.WhenAll(Capture(() => adminA.ResolveDisputeAsync(dispute.Id, true, "Approve refund after review.")),
            Capture(() => adminB.ResolveDisputeAsync(dispute.Id, false, "Dismiss after reviewing evidence.")));
        Assert.Single(outcomes, x => x is null);
        var final = await db.OrderDisputes.AsNoTracking().SingleAsync(x => x.Id == dispute.Id);
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id);
        if (final.Status == OrderDisputeStatus.Refunded)
        {
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued));
        }
        else
        {
            Assert.Equal(OrderDisputeStatus.Dismissed, final.Status);
            Assert.Equal(OrderStatus.AwaitingDelivery, order.Status);
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued).ToListAsync());
        }
        Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.PayoutEligible).ToListAsync());
    }

    [PostgresFact]
    public async Task Refund_provider_rejection_does_not_refund_and_keeps_dispute_active_for_explicit_dismissal()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-refund-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(path);
            var p = await CreateDisputePurchaseAsync(db, provider);
            var dispute = await p.Buyer.OpenDisputeAsync(p.Order.Id, DisputeReason.Damaged, "The item was damaged when received.");
            provider.RefundMode = SimulatedRefundMode.ExplicitRejection;
            var admin = new MarketplaceService(db, new AdminActor(), provider);
            var result = await admin.ResolveDisputeAsync(dispute.Id, true, "Approve a full refund.");
            Assert.Equal(RefundOperationStatus.Failed, result!.Status);
            Assert.Equal(OrderDisputeStatus.NeedsReview, (await db.OrderDisputes.AsNoTracking().SingleAsync(x => x.Id == dispute.Id)).Status);
            Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).Status);
            Assert.Empty(await db.FinancialEvents.Where(x => x.OrderId == p.Order.Id && x.EventType == FinancialEvent.RefundIssued).ToListAsync());
            await admin.ResolveDisputeAsync(dispute.Id, false, "Provider declined the simulated refund; close after review.");
            Assert.Equal(OrderDisputeStatus.Dismissed, (await db.OrderDisputes.AsNoTracking().SingleAsync(x => x.Id == dispute.Id)).Status);
            Assert.Equal(DisputeStatus.None, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.Order.Id)).DisputeStatus);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }
}
