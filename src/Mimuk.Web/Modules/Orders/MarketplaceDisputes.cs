using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Payments;

namespace Mimuk.Web.Modules.Orders;

public sealed partial class MarketplaceService
{
    public async Task<OrderDispute> OpenDisputeAsync(Guid orderId, DisputeReason reason, string explanation,
        CancellationToken token = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        ValidateExplanation(explanation);
        if (!Enum.IsDefined(reason)) throw new DomainRuleException("Choose a valid dispute reason.");
        await using var db = context.CreateUnitOfWork();
        await using var tx = await LockOrderAsync(db, orderId, token);
        var order = await db.Orders.SingleOrDefaultAsync(x => x.Id == orderId && x.BuyerId == buyerId, token)
            ?? throw new UnauthorizedAccessException("Order unavailable.");
        await LockListingAsync(db, order.ListingId, token);
        order = await db.Orders.SingleAsync(x => x.Id == orderId && x.BuyerId == buyerId, token);

        var active = await db.OrderDisputes.Include(x => x.Messages)
            .SingleOrDefaultAsync(x => x.OrderId == orderId &&
                (x.Status == OrderDisputeStatus.Open || x.Status == OrderDisputeStatus.RefundPending || x.Status == OrderDisputeStatus.NeedsReview), token);
        if (active is not null) return active;
        if (order.Status is not (OrderStatus.AwaitingDelivery or OrderStatus.Delivered) ||
            order.PaymentStatus != PaymentStatus.Confirmed || order.PayoutStatus != SellerPayoutStatus.NotEligible ||
            order.DisputeStatus != DisputeStatus.None)
            throw new DomainRuleException("A dispute can only be opened for a paid order awaiting delivery or buyer acceptance.");
        _ = await VerifiedPaymentAsync(db, order, token);

        var now = time.GetUtcNow();
        var dispute = new OrderDispute { OrderId = orderId, BuyerId = buyerId, Reason = reason,
            OpenedAtUtc = now, OpenedByUserId = buyerId };
        dispute.Messages.Add(new OrderDisputeMessage { DisputeId = dispute.Id, ActorUserId = buyerId,
            Role = DisputeMessageRole.Buyer, CreatedAtUtc = now, Explanation = explanation.Trim() });
        order.DisputeStatus = DisputeStatus.Open;
        db.OrderDisputes.Add(dispute);
        await SaveAsync(db, tx, token);
        return dispute;
    }

    public async Task<List<OrderDispute>> BuyerDisputesAsync(Guid orderId, CancellationToken token = default)
    {
        var buyerId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        var ownsOrder = await db.Orders.AnyAsync(x => x.Id == orderId && x.BuyerId == buyerId, token);
        if (!ownsOrder) throw new UnauthorizedAccessException("Order unavailable.");
        return await db.OrderDisputes.AsNoTracking().Include(x => x.Messages)
            .Where(x => x.OrderId == orderId && x.BuyerId == buyerId).OrderBy(x => x.OpenedAtUtc).ToListAsync(token);
    }

    public async Task<List<OrderDispute>> SellerDisputesAsync(CancellationToken token = default)
    {
        var userId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        return await db.OrderDisputes.AsNoTracking().Include(x => x.Order!).ThenInclude(x => x!.Listing)
            .Include(x => x.Messages).Where(x => db.Sellers.Any(s => s.Id == x.Order!.SellerId && s.UserId == userId))
            .OrderByDescending(x => x.OpenedAtUtc).ToListAsync(token);
    }

    public async Task<List<OrderDispute>> AdminDisputesAsync(CancellationToken token = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        await using var db = context.CreateUnitOfWork();
        return await db.OrderDisputes.AsNoTracking().Include(x => x.Order!).ThenInclude(x => x!.Listing)
            .Include(x => x.Messages).OrderByDescending(x => x.OpenedAtUtc).ToListAsync(token);
    }

    public async Task SubmitSellerDisputeResponseAsync(Guid disputeId, string explanation, CancellationToken token = default)
    {
        ValidateExplanation(explanation);
        var userId = await actor.GetUserIdAsync();
        await using var db = context.CreateUnitOfWork();
        var orderId = await db.OrderDisputes.Where(x => x.Id == disputeId).Select(x => (Guid?)x.OrderId).SingleOrDefaultAsync(token)
            ?? throw new UnauthorizedAccessException("Dispute unavailable.");
        await using var tx = await LockOrderAsync(db, orderId, token);
        var dispute = await db.OrderDisputes.SingleAsync(x => x.Id == disputeId, token);
        var order = await db.Orders.SingleAsync(x => x.Id == orderId, token);
        await LockListingAsync(db, order.ListingId, token);
        var sellerOwns = await db.Sellers.AnyAsync(x => x.Id == order.SellerId && x.UserId == userId, token);
        if (!sellerOwns) throw new UnauthorizedAccessException("Dispute unavailable.");
        if (dispute.Status != OrderDisputeStatus.Open || order.DisputeStatus != DisputeStatus.Open)
            throw new DomainRuleException("The seller can respond while the dispute is open.");
        db.OrderDisputeMessages.Add(new OrderDisputeMessage { DisputeId = disputeId, ActorUserId = userId,
            Role = DisputeMessageRole.Seller, CreatedAtUtc = time.GetUtcNow(), Explanation = explanation.Trim() });
        await SaveAsync(db, tx, token);
    }

    public async Task<RefundOperation?> ResolveDisputeAsync(Guid disputeId, bool approveRefund, string explanation,
        CancellationToken token = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        ValidateExplanation(explanation);
        var adminId = await actor.GetUserIdAsync();
        Guid orderId;
        await using (var lookup = context.CreateUnitOfWork())
            orderId = await lookup.OrderDisputes.Where(x => x.Id == disputeId).Select(x => (Guid?)x.OrderId).SingleOrDefaultAsync(token)
                ?? throw new DomainRuleException("Dispute unavailable.");

        RefundOperation? operation;
        var newOperation = false;
        await using (var db = context.CreateUnitOfWork())
        await using (var tx = await LockOrderAsync(db, orderId, token))
        {
            var dispute = await db.OrderDisputes.SingleAsync(x => x.Id == disputeId, token);
            var order = await db.Orders.SingleAsync(x => x.Id == orderId, token);
            await LockListingAsync(db, order.ListingId, token);
            if (dispute.Status == OrderDisputeStatus.Refunded)
            {
                if (!approveRefund) throw new DomainRuleException("A confirmed refund cannot be dismissed.");
                return await db.RefundOperations.AsNoTracking().SingleAsync(x => x.DisputeId == disputeId, token);
            }
            if (dispute.Status == OrderDisputeStatus.Dismissed)
                throw new DomainRuleException("This dispute has already been dismissed.");

            if (!approveRefund)
            {
                if (dispute.Status == OrderDisputeStatus.RefundPending)
                    throw new DomainRuleException("A refund outcome is still being verified. Reconcile it before dismissing the dispute.");
                var previous = await db.RefundOperations.SingleOrDefaultAsync(x => x.DisputeId == disputeId, token);
                if (previous is not null && (previous.Status is RefundOperationStatus.Pending or RefundOperationStatus.Unknown or
                    RefundOperationStatus.Confirmed or RefundOperationStatus.NeedsReview))
                    throw new DomainRuleException("A refund outcome is unresolved or confirmed and cannot be dismissed.");
                dispute.Status = OrderDisputeStatus.Dismissed;
                dispute.ResolutionRequestedByUserId = adminId;
                dispute.ResolutionRequestedAtUtc = time.GetUtcNow();
                dispute.ResolvedByUserId = adminId;
                dispute.ResolvedAtUtc = time.GetUtcNow();
                dispute.ResolutionReason = explanation.Trim();
                order.DisputeStatus = DisputeStatus.None;
                await SaveAsync(db, tx, token);
                return null;
            }

            if (dispute.Status is not (OrderDisputeStatus.Open or OrderDisputeStatus.RefundPending or OrderDisputeStatus.NeedsReview))
                throw new DomainRuleException("This dispute cannot be resolved with a refund.");
            if (order.Status is not (OrderStatus.AwaitingDelivery or OrderStatus.Delivered) ||
                order.PaymentStatus != PaymentStatus.Confirmed || order.PayoutStatus != SellerPayoutStatus.NotEligible)
                throw new DomainRuleException("Only a paid, uncompleted order without settlement eligibility can be refunded.");
            var payment = await VerifiedPaymentAsync(db, order, token);
            if (await db.FinancialEvents.AnyAsync(x => x.OrderId == orderId && x.EventType == FinancialEvent.PayoutEligible, token))
                throw new DomainRuleException("This order already has a settlement outcome and needs manual financial review.");

            operation = await db.RefundOperations.SingleOrDefaultAsync(x => x.OrderId == orderId, token);
            if (operation is null)
            {
                operation = new RefundOperation { OrderId = orderId, DisputeId = disputeId, PaymentId = payment.Id,
                    ProviderIdempotencyKey = $"mimuk-refund-{orderId:N}", ProviderReference = payment.ProviderReference,
                    Amount = payment.Amount, Currency = payment.Currency,
                    CreatedAtUtc = time.GetUtcNow() };
                db.RefundOperations.Add(operation);
                newOperation = true;
            }
            else if (operation.Status is RefundOperationStatus.Confirmed or RefundOperationStatus.Failed or RefundOperationStatus.NeedsReview)
                throw new DomainRuleException("This refund operation is terminal and requires manual review.");
            dispute.Status = OrderDisputeStatus.RefundPending;
            dispute.ResolutionRequestedByUserId = adminId;
            dispute.ResolutionRequestedAtUtc = dispute.ResolutionRequestedAtUtc ?? time.GetUtcNow();
            dispute.ResolutionReason = explanation.Trim();
            operation.AttemptCount++;
            operation.LastAttemptAtUtc = time.GetUtcNow();
            db.RefundReconciliationAudits.Add(new RefundReconciliationAudit { RefundOperationId = operation.Id,
                AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = operation.Status.ToString(), Outcome = "Submitted",
                Detail = "Stable provider refund operation submitted for reconciliation." });
            await SaveAsync(db, tx, token);
        }

        ProviderRefundSnapshot snapshot;
        try
        {
            snapshot = await paymentProvider.GetRefundOperationAsync(operation!.ProviderIdempotencyKey, token);
            if (snapshot.Status == ProviderOperationStatus.Unknown && newOperation)
            {
                var result = await paymentProvider.RefundAsync(operation.ProviderReference, operation.Amount, operation.Currency,
                    operation.ProviderIdempotencyKey, token);
                snapshot = await paymentProvider.GetRefundOperationAsync(operation.ProviderIdempotencyKey, token);
                if (snapshot.Status == ProviderOperationStatus.Unknown)
                    snapshot = new(result, operation.ProviderIdempotencyKey, operation.ProviderReference, operation.Amount, operation.Currency);
            }
        }
        catch (Exception ex)
        {
            await MarkRefundUnknownAsync(operation!.Id, ex.Message, token);
            throw;
        }
        return await FinalizeRefundAsync(operation!.Id, snapshot, token);
    }

    public async Task<int> ReconcileRefundsAsync(CancellationToken token = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException("Administrator access is required.");
        await using var db = context.CreateUnitOfWork();
        var ids = await db.RefundOperations.AsNoTracking()
            .Where(x => x.Status == RefundOperationStatus.Pending || x.Status == RefundOperationStatus.Unknown)
            .OrderBy(x => x.CreatedAtUtc).Select(x => x.Id).Take(100).ToListAsync(token);
        var recovered = 0;
        foreach (var id in ids)
        {
            RefundOperation? operation;
            ProviderRefundSnapshot snapshot;
            await using (var recoveryDb = context.CreateUnitOfWork())
            {
                var candidate = await recoveryDb.RefundOperations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
                if (candidate is null) continue;
                await using var recoveryTx = await LockOrderAsync(recoveryDb, candidate.OrderId, token);
                operation = await recoveryDb.RefundOperations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
                if (operation is null || operation.Status is not (RefundOperationStatus.Pending or RefundOperationStatus.Unknown)) continue;
                snapshot = await paymentProvider.GetRefundOperationAsync(operation.ProviderIdempotencyKey, token);
            }
            if (snapshot.Status == ProviderOperationStatus.Unknown)
            {
                await WriteRefundAuditAsync(id, snapshot.Status, "ManualReview", "Provider has no authoritative refund result.", token);
                continue;
            }
            var result = await FinalizeRefundAsync(id, snapshot, token);
            if (result.Status == RefundOperationStatus.Confirmed) recovered++;
        }
        return recovered;
    }

    private async Task<RefundOperation> FinalizeRefundAsync(Guid operationId, ProviderRefundSnapshot provider, CancellationToken token)
    {
        await using var db = context.CreateUnitOfWork();
        var orderId = await db.RefundOperations.Where(x => x.Id == operationId).Select(x => x.OrderId).SingleAsync(token);
        await using var tx = await LockOrderAsync(db, orderId, token);
        var order = await db.Orders.SingleAsync(x => x.Id == orderId, token);
        await LockListingAsync(db, order.ListingId, token);
        var operation = await db.RefundOperations.SingleAsync(x => x.Id == operationId, token);
        var dispute = await db.OrderDisputes.SingleAsync(x => x.Id == operation.DisputeId, token);
        if (operation.Status == RefundOperationStatus.Confirmed)
        {
            AddRefundAudit(db, operation, provider.Status, "AlreadyFinalized", "Repeated provider observation matched an already finalized refund; no financial effect was added.");
            await SaveAsync(db, tx, token);
            return operation;
        }
        if (provider.Status is ProviderOperationStatus.Unknown or ProviderOperationStatus.Pending)
        {
            operation.Status = RefundOperationStatus.Unknown;
            dispute.Status = OrderDisputeStatus.RefundPending;
            AddRefundAudit(db, operation, provider.Status, "Unresolved", "Provider has not confirmed the refund; the order remains unchanged.");
        }
        else if (provider.Status == ProviderOperationStatus.Rejected)
        {
            operation.Status = RefundOperationStatus.Failed;
            dispute.Status = OrderDisputeStatus.NeedsReview;
            AddRefundAudit(db, operation, provider.Status, "NeedsReview", "Provider explicitly rejected the refund. The order remains unchanged.");
        }
        else
        {
            var matches = (provider.Amount is null || provider.Amount == operation.Amount) &&
                (string.IsNullOrWhiteSpace(provider.Currency) || provider.Currency == operation.Currency) &&
                (string.IsNullOrWhiteSpace(provider.PaymentReference) || provider.PaymentReference ==
                    await db.Payments.Where(x => x.Id == operation.PaymentId).Select(x => x.ProviderReference).SingleAsync(token));
            var paid = await db.Payments.AsNoTracking().SingleAsync(x => x.Id == operation.PaymentId, token);
            matches &= paid.Amount == operation.Amount && paid.Currency == operation.Currency && paid.Status == PaymentStatus.Confirmed;
            var payoutExists = await db.FinancialEvents.AnyAsync(x => x.OrderId == orderId && x.EventType == FinancialEvent.PayoutEligible, token);
            if (!matches || payoutExists || order.PayoutStatus != SellerPayoutStatus.NotEligible || order.DisputeStatus != DisputeStatus.Open)
            {
                operation.Status = RefundOperationStatus.NeedsReview;
                dispute.Status = OrderDisputeStatus.NeedsReview;
                AddRefundAudit(db, operation, provider.Status, "NeedsReview", "Provider refund data or order settlement state did not match the durable original payment.");
            }
            else
            {
                var refundedAt = time.GetUtcNow();
                order.MarkRefunded();
                order.DisputeStatus = DisputeStatus.ResolvedForBuyer;
                operation.ProviderReference = provider.Reference;
                operation.Status = RefundOperationStatus.Confirmed;
                operation.ConfirmedAtUtc = refundedAt;
                dispute.Status = OrderDisputeStatus.Refunded;
                dispute.ResolvedByUserId = dispute.ResolutionRequestedByUserId;
                dispute.ResolvedAtUtc = refundedAt;
                db.FinancialEvents.Add(new FinancialEvent { OrderId = orderId, PaymentId = paid.Id,
                    EventType = FinancialEvent.RefundIssued, Amount = paid.Amount, Currency = paid.Currency,
                    OccurredAtUtc = refundedAt, RecordedByUserId = dispute.ResolutionRequestedByUserId });
                AddRefundAudit(db, operation, provider.Status, "Confirmed", "Full refund confirmed for the original payment amount and currency.");
            }
        }
        await SaveAsync(db, tx, token);
        return operation;
    }

    private async Task MarkRefundUnknownAsync(Guid operationId, string detail, CancellationToken token)
    {
        await using var db = context.CreateUnitOfWork();
        var orderId = await db.RefundOperations.Where(x => x.Id == operationId).Select(x => x.OrderId).SingleAsync(token);
        await using var tx = await LockOrderAsync(db, orderId, token);
        var operation = await db.RefundOperations.SingleAsync(x => x.Id == operationId, token);
        if (operation.Status != RefundOperationStatus.Confirmed)
        {
            operation.Status = RefundOperationStatus.Unknown;
            AddRefundAudit(db, operation, ProviderOperationStatus.Unknown, "Unresolved", detail);
        }
        await SaveAsync(db, tx, token);
    }

    private async Task WriteRefundAuditAsync(Guid operationId, ProviderOperationStatus status, string outcome, string detail, CancellationToken token)
    {
        await using var db = context.CreateUnitOfWork();
        var operation = await db.RefundOperations.SingleAsync(x => x.Id == operationId, token);
        AddRefundAudit(db, operation, status, outcome, detail);
        await db.SaveChangesAsync(token);
    }

    private void AddRefundAudit(MimukDbContext db, RefundOperation operation, ProviderOperationStatus status, string outcome, string detail) =>
        db.RefundReconciliationAudits.Add(new RefundReconciliationAudit { RefundOperationId = operation.Id,
            AttemptedAtUtc = time.GetUtcNow(), ProviderStatus = status.ToString(), Outcome = outcome,
            Detail = detail.Length > 500 ? detail[..500] : detail });

    private static void ValidateExplanation(string explanation)
    {
        if (string.IsNullOrWhiteSpace(explanation) || explanation.Trim().Length is < 5 or > 2000)
            throw new DomainRuleException("Provide an explanation between 5 and 2000 characters.");
    }
}
