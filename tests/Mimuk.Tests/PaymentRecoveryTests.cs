using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Payments;
using System.Diagnostics;
using System.Text.Json;

namespace Mimuk.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task Unknown_payment_is_only_queried_and_is_never_blindly_resubmitted()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var order = await new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider()).CreateOrderAsync(listing.Id);
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-unknown-payment-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new SimulatedPaymentProvider(path) { Mode = SimulatedPaymentMode.TimeoutBeforeProcessing };
            var buyerService = new MarketplaceService(db, new Buyer(buyer.Id), provider);
            await Assert.ThrowsAsync<TimeoutException>(() => buyerService.PayAsync(order.Id, "unknown-payment-operation-key"));
            Assert.Equal(0, await new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(path)).ReconcilePaymentsAsync());
            var repeated = await buyerService.PayAsync(order.Id, "unknown-payment-operation-key");
            Assert.Equal(PaymentStatus.Unknown, repeated.Status);
            Assert.Equal(ProviderOperationStatus.Unknown, await new SimulatedPaymentProvider(path).GetStatusAsync(repeated.ProviderIdempotencyKey, CancellationToken.None));
            Assert.Equal(1, await db.PaymentReconciliationAudits.CountAsync(x => x.PaymentId == repeated.Id && x.Outcome == "Unresolved"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
        }
    }

    [PostgresFact]
    public async Task Killed_process_after_provider_success_recovers_from_postgres_and_provider_files()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
        await db.Database.MigrateAsync();
        var buyer = new ApplicationUser { Id = Guid.NewGuid() };
        var listing = NewListing();
        db.AddRange(buyer, listing);
        await db.SaveChangesAsync();
        var order = await new MarketplaceService(db, new Buyer(buyer.Id), new SimulatedPaymentProvider()).CreateOrderAsync(listing.Id);
        var path = Path.Combine(Path.GetTempPath(), $"mimuk-crash-provider-{Guid.NewGuid():N}.json");
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Mimuk.slnx"))) repo = repo.Parent;
        Assert.NotNull(repo);
        try
        {
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = repo!.FullName };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add("-t:Rebuild");
            start.ArgumentList.Add(Path.Combine(repo.FullName, "tests/Mimuk.CrashChild/Mimuk.CrashChild.csproj"));
            start.ArgumentList.Add("-c"); start.ArgumentList.Add("Release");
            using (var build = Process.Start(start)!)
            {
                var stdout = build.StandardOutput.ReadToEndAsync();
                var stderr = build.StandardError.ReadToEndAsync();
                await build.WaitForExitAsync();
                Assert.True(build.ExitCode == 0, await stdout + await stderr);
            }
            var childDll = Path.Combine(repo.FullName, "tests/Mimuk.CrashChild/bin/Release/net10.0/Mimuk.CrashChild.dll");
            var child = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = repo.FullName };
            child.ArgumentList.Add(childDll); child.ArgumentList.Add("--mimuk-crash-after-provider-success");
            child.RedirectStandardOutput = false;
            child.RedirectStandardError = false;
            child.Environment["MIMUK_CRASH_TEST_POSTGRES"] = testConnectionString;
            child.Environment["MIMUK_CRASH_TEST_SCHEMA"] = schema;
            child.Environment["MIMUK_CRASH_ORDER_ID"] = order.Id.ToString();
            child.Environment["MIMUK_CRASH_BUYER_ID"] = buyer.Id.ToString();
            child.Environment["MIMUK_CRASH_PROVIDER_PATH"] = path;
            var checkpoint = path + ".checkpoint";
            child.Environment["MIMUK_CRASH_CHECKPOINT"] = checkpoint;
            using var process = Process.Start(child)!;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!File.Exists(checkpoint) && !process.HasExited && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            if (!File.Exists(checkpoint))
            {
                var exit = process.HasExited ? process.ExitCode.ToString() : "still running";
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                Assert.Fail($"Child did not reach provider success checkpoint ({exit}).");
            }
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.NotEqual(0, process.ExitCode);
            Assert.Equal(PaymentStatus.Pending, (await db.Payments.AsNoTracking().SingleAsync(x => x.OrderId == order.Id)).Status);

            var restartedProvider = new SimulatedPaymentProvider(path);
            var recovered = await new MarketplaceService(db, new AdminActor(), restartedProvider).ReconcilePaymentsAsync();
            Assert.Equal(1, recovered);
            Assert.Equal(0, await new MarketplaceService(db, new AdminActor(), restartedProvider).ReconcilePaymentsAsync());
            Assert.Equal(PaymentStatus.Confirmed, (await db.Payments.AsNoTracking().SingleAsync(x => x.OrderId == order.Id)).Status);
            Assert.Equal(1, await db.FinancialEvents.CountAsync(x => x.OrderId == order.Id && x.EventType == FinancialEvent.PaymentConfirmed));
            Assert.Single(JsonDocument.Parse(await File.ReadAllTextAsync(path)).RootElement.EnumerateObject());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".refunds.json")) File.Delete(path + ".refunds.json");
            if (File.Exists(path + ".checkpoint")) File.Delete(path + ".checkpoint");
        }
    }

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
            var concurrent = await Task.WhenAll(restarted.ReconcilePaymentsAsync(),
                new MarketplaceService(db, new AdminActor(), new SimulatedPaymentProvider(statePath)).ReconcilePaymentsAsync());
            Assert.InRange(concurrent.Sum(), 1, 2);
            Assert.All(concurrent, count => Assert.InRange(count, 0, 1));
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
