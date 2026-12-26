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
    public async Task Timeout_after_provider_success_is_recovered_after_a_new_service_instance_exactly_once()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var order = await new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider())
            .CreateOrderAsync(listing.Id);
        var statePath = Path.Combine(Path.GetTempPath(), $"mimuk-provider-{Guid.NewGuid():N}.json");
        try
        {
            var firstProvider = new SimulatedPaymentProvider(statePath) { Mode = SimulatedPaymentMode.TimeoutAfterProcessing };
            var first = new MarketplaceService(db, new Buyer(buyer.Id), firstProvider);
            await Assert.ThrowsAsync<TimeoutException>(() => first.PayAsync(order.Id, "provider-timeout-after"));
            Assert.Equal(PaymentStatus.Unknown, (await db.Payments.AsNoTracking().SingleAsync()).Status);
            Assert.Empty(await db.FinancialEvents.ToListAsync());

            var restartedProvider = new SimulatedPaymentProvider(statePath);
            var restarted = new MarketplaceService(db, new AdminActor(), restartedProvider);
            Assert.Equal(1, await restarted.ReconcilePaymentsAsync());
            Assert.Equal(0, await restarted.ReconcilePaymentsAsync());
            Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync()).Status);
            Assert.Equal(PaymentStatus.Confirmed, (await db.Payments.AsNoTracking().SingleAsync()).Status);
            Assert.Single(await db.FinancialEvents.Where(x => x.EventType == FinancialEvent.PaymentConfirmed).ToListAsync());
            Assert.Equal(ProviderOperationStatus.Confirmed,
                await restartedProvider.GetStatusAsync($"mimuk-payment-{order.Id:N}", CancellationToken.None));
        }
        finally
        {
            if (File.Exists(statePath)) File.Delete(statePath);
        }
    }

    [PostgresFact]
    public async Task Delayed_confirmation_remains_unresolved_until_repeatable_reconciliation_observes_provider_success()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var order = await new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider())
            .CreateOrderAsync(listing.Id);
        var statePath = Path.Combine(Path.GetTempPath(), $"mimuk-provider-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(statePath) { Mode = SimulatedPaymentMode.DelayedConfirmation };
            var buyerService = new MarketplaceService(db, new Buyer(buyer.Id), provider);
            Assert.Equal(PaymentStatus.Unknown, (await buyerService.PayAsync(order.Id, "provider-delayed-confirmation")).Status);
            Assert.Equal(OrderStatus.Created, (await db.Orders.AsNoTracking().SingleAsync()).Status);
            Assert.Equal(1, await new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(statePath))
                .ReconcilePaymentsAsync());
            Assert.Equal(OrderStatus.AwaitingDelivery, (await db.Orders.AsNoTracking().SingleAsync()).Status);
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.EventType == FinancialEvent.PaymentConfirmed));
            Assert.Equal(0, await new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(statePath))
                .ReconcilePaymentsAsync());
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.EventType == FinancialEvent.PaymentConfirmed));
            Assert.True(await db.PaymentReconciliationAudits.CountAsync(x => x.PaymentId == db.Payments.Select(p => p.Id).Single()) >= 2);
        }
        finally
        {
            if (File.Exists(statePath)) File.Delete(statePath);
        }
    }

    [PostgresFact]
    public async Task Provider_amount_and_currency_mismatch_is_preserved_and_sent_for_manual_review()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var order = await new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider())
            .CreateOrderAsync(listing.Id);
        var service = new MarketplaceService(db, new Buyer(buyer.Id), new MismatchedProvider(order.Id, 99m, "USD"));

        var payment = await service.PayAsync(order.Id, "provider-amount-mismatch");

        Assert.Equal(PaymentStatus.NeedsReview, payment.Status);
        Assert.Equal(OrderStatus.Invalidated, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        var evt = await db.FinancialEvents.SingleAsync(x => x.EventType == FinancialEvent.PaymentConfirmed);
        Assert.Equal(99m, evt.Amount);
        Assert.Equal("USD", evt.Currency);
        Assert.Empty(await db.FinancialEvents.Where(x => x.EventType == FinancialEvent.PayoutEligible).ToListAsync());
        Assert.Contains(await db.PaymentReconciliationAudits.Select(x => x.Detail).ToListAsync(), x => x.Contains("did not match"));
    }

    private sealed class AdminActor : IActorContext
    {
        private readonly Guid id = Guid.NewGuid();
        public Task<Guid> GetUserIdAsync() => Task.FromResult(id);
        public Task<bool> IsAdministratorAsync() => Task.FromResult(true);
    }

    private sealed class MismatchedProvider(Guid orderId, decimal amount, string currency) : IPaymentProvider
    {
        public Task<ProviderPaymentResult> ConfirmAsync(Guid id, decimal requestedAmount, string requestedCurrency, string key, CancellationToken token) =>
            Task.FromResult(new ProviderPaymentResult(true, "SIM-MISMATCH", "Provider accepted mismatched amount."));
        public Task<ProviderOperationSnapshot> GetOperationAsync(string key, CancellationToken token) =>
            Task.FromResult(new ProviderOperationSnapshot(ProviderOperationStatus.Confirmed, "SIM-MISMATCH", orderId, amount, currency));
    }
}
