namespace Mimuk.Web.Modules.Payments;

public sealed record ProviderPaymentResult(bool Confirmed, string Reference, string Description);

public interface IPaymentProvider
{
    Task<ProviderPaymentResult> ConfirmAsync(Guid orderId, decimal amount, string currency, string idempotencyKey, CancellationToken cancellationToken);
}

public sealed class SimulatedPaymentProvider : IPaymentProvider
{
    public Task<ProviderPaymentResult> ConfirmAsync(Guid orderId, decimal amount, string currency, string idempotencyKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ProviderPaymentResult(true, $"SIM-{idempotencyKey[..12]}", "Simulated payment; no money was processed."));
    }
}
