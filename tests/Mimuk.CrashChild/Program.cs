using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Payments;

if (args.Length == 0 || args[0] != "--mimuk-crash-after-provider-success")
    throw new ArgumentException("Expected the crash checkpoint command.");
var connection = Environment.GetEnvironmentVariable("MIMUK_CRASH_TEST_POSTGRES")
    ?? throw new InvalidOperationException("MIMUK_CRASH_TEST_POSTGRES is required.");
var schema = Environment.GetEnvironmentVariable("MIMUK_CRASH_TEST_SCHEMA")
    ?? throw new InvalidOperationException("MIMUK_CRASH_TEST_SCHEMA is required.");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
builder.Services.AddMarketplaceIdentity(builder.Environment,
    new Npgsql.NpgsqlConnectionStringBuilder(connection) { SearchPath = schema, Pooling = false }.ConnectionString);
await using var app = builder.Build();
await using var scope = app.Services.CreateAsyncScope();
var db = scope.ServiceProvider.GetRequiredService<MimukDbContext>();
var orderId = Guid.Parse(Environment.GetEnvironmentVariable("MIMUK_CRASH_ORDER_ID")!);
var providerPath = Environment.GetEnvironmentVariable("MIMUK_CRASH_PROVIDER_PATH")!;
var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == orderId);
var providerKey = $"mimuk-payment-{orderId:N}";
db.Payments.Add(new PaymentRecord { OrderId = orderId, IdempotencyKey = "process-kill-idempotency-key-001",
    ProviderIdempotencyKey = providerKey, ProviderReference = providerKey, Amount = order.Total, Currency = order.Currency,
    Status = Mimuk.Web.Modules.Marketplace.PaymentStatus.Pending, CreatedAtUtc = DateTimeOffset.UtcNow });
await db.SaveChangesAsync();
await new SimulatedPaymentProvider(providerPath).ConfirmAsync(orderId, order.Total, order.Currency, providerKey, CancellationToken.None);
await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("MIMUK_CRASH_CHECKPOINT")!, "PROVIDER_SUCCESS_PERSISTED");
await Task.Delay(Timeout.InfiniteTimeSpan);
