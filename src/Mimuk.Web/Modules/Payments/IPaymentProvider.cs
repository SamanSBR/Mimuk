namespace Mimuk.Web.Modules.Payments;

using System.Text.Json;

public sealed record ProviderPaymentResult(bool Confirmed, string Reference, string Description,
    ProviderOperationStatus Status = ProviderOperationStatus.Confirmed);
public enum ProviderOperationStatus { Unknown, Pending, Confirmed, Rejected }
public enum SimulatedPaymentMode { Success, ExplicitRejection, TimeoutBeforeProcessing, TimeoutAfterProcessing, DelayedConfirmation, TemporarilyUnavailable }
public enum SimulatedRefundMode { Success, ExplicitRejection, TimeoutBeforeProcessing, TimeoutAfterProcessing, TemporarilyUnavailable, DelayedConfirmation }
public sealed record ProviderOperationSnapshot(ProviderOperationStatus Status, string Reference, Guid? OrderId, decimal? Amount, string? Currency);
public sealed record ProviderRefundSnapshot(ProviderOperationStatus Status, string Reference, string PaymentReference, decimal? Amount, string? Currency);

public interface IPaymentProvider
{
    Task<ProviderPaymentResult> ConfirmAsync(Guid orderId, decimal amount, string currency, string idempotencyKey, CancellationToken cancellationToken);
    Task<ProviderOperationStatus> GetStatusAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult(ProviderOperationStatus.Unknown);
    async Task<ProviderOperationSnapshot> GetOperationAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        new(await GetStatusAsync(idempotencyKey, cancellationToken), "", null, null, null);
    Task<ProviderOperationStatus> RefundAsync(string paymentReference, decimal amount, string currency, string idempotencyKey,
        CancellationToken cancellationToken) => Task.FromResult(ProviderOperationStatus.Unknown);
    Task<ProviderRefundSnapshot> GetRefundOperationAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderRefundSnapshot(ProviderOperationStatus.Unknown, "", "", null, null));
}

public sealed class SimulatedPaymentProvider : IPaymentProvider
{
    private readonly SimulatedProviderState state;
    public SimulatedPaymentMode Mode { get; set; } = ReadMode<SimulatedPaymentMode>("MIMUK_SIMULATOR_MODE");
    public SimulatedPaymentProvider(string? statePath = null) => state = string.IsNullOrWhiteSpace(statePath)
        ? SimulatedProviderState.Default : new SimulatedProviderState(statePath);
    public Task<ProviderPaymentResult> ConfirmAsync(Guid orderId, decimal amount, string currency, string idempotencyKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reference = $"SIM-{idempotencyKey[..Math.Min(12, idempotencyKey.Length)]}";
        var result = state.Confirm(idempotencyKey, orderId, amount, currency, reference, Mode);
        return Task.FromResult(result);
    }

    public Task<ProviderOperationStatus> GetStatusAsync(string idempotencyKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(state.Status(idempotencyKey));
    }

    public Task<ProviderOperationSnapshot> GetOperationAsync(string idempotencyKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(state.Snapshot(idempotencyKey));
    }

    public SimulatedRefundMode RefundMode { get; set; } = ReadMode<SimulatedRefundMode>("MIMUK_SIMULATOR_REFUND_MODE");
    public Task<ProviderOperationStatus> RefundAsync(string paymentReference, decimal amount, string currency, string idempotencyKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(state.Refund(paymentReference, amount, currency, idempotencyKey, RefundMode));
    }
    public Task<ProviderRefundSnapshot> GetRefundOperationAsync(string idempotencyKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(state.RefundSnapshot(idempotencyKey));
    }

    private static T ReadMode<T>(string variable) where T : struct, Enum
    {
        var configured = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(configured)) return default;
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ??
            Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
        if (environment is not ("Development" or "Testing"))
            throw new InvalidOperationException("Simulator failure injection is restricted to Development and Testing.");
        return Enum.TryParse<T>(configured, true, out var mode) ? mode :
            throw new InvalidOperationException($"Invalid simulator mode in {variable}.");
    }
}

internal sealed class SimulatedProviderState
{
    private readonly object gate = new();
    private readonly string path;
    private readonly string refundPath;
    private static readonly Lazy<SimulatedProviderState> Instance = new(() => new());
    public static SimulatedProviderState Default => Instance.Value;
    public SimulatedProviderState(string? statePath = null)
    {
        path = statePath ?? Environment.GetEnvironmentVariable("MIMUK_SIMULATOR_STATE") ??
            System.IO.Path.Combine(AppContext.BaseDirectory, "simulated-provider-state.json");
        refundPath = path + ".refunds.json";
    }

    private Dictionary<string, StoredPayment> Read()
    {
        lock (gate)
        {
            if (!File.Exists(path)) return new(StringComparer.Ordinal);
            return JsonSerializer.Deserialize<Dictionary<string, StoredPayment>>(File.ReadAllText(path)) ?? new(StringComparer.Ordinal);
        }
    }

    private void Write(Dictionary<string, StoredPayment> rows)
    {
        lock (gate)
        {
            var directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(rows));
            File.Move(temp, path, true);
        }
    }

    public ProviderPaymentResult Confirm(string key, Guid orderId, decimal amount, string currency, string reference, SimulatedPaymentMode mode)
    {
        if (mode == SimulatedPaymentMode.TemporarilyUnavailable) throw new IOException("Simulated provider is temporarily unavailable.");
        if (mode == SimulatedPaymentMode.TimeoutBeforeProcessing) throw new TimeoutException("Simulated timeout before processing.");
        return WithProcessLock(path, () =>
        {
            var rows = Read();
            if (!rows.TryGetValue(key, out var existing))
            {
                var status = mode == SimulatedPaymentMode.ExplicitRejection ? ProviderOperationStatus.Rejected :
                    mode == SimulatedPaymentMode.DelayedConfirmation ? ProviderOperationStatus.Pending : ProviderOperationStatus.Confirmed;
                existing = new(orderId, amount, currency, reference, status);
                rows[key] = existing;
                Write(rows);
            }
            if (mode == SimulatedPaymentMode.TimeoutAfterProcessing && existing.Status == ProviderOperationStatus.Confirmed)
                throw new TimeoutException("Simulated timeout after successful processing.");
            return new ProviderPaymentResult(existing.Status == ProviderOperationStatus.Confirmed, existing.Reference,
                existing.Status == ProviderOperationStatus.Confirmed ? "Simulated payment; no money was processed." : "Simulated payment was rejected or delayed.", existing.Status);
        });
    }

    public ProviderOperationStatus Status(string key)
    {
        return WithProcessLock(path, () =>
        {
            var rows = Read();
            if (!rows.TryGetValue(key, out var row)) return ProviderOperationStatus.Unknown;
            if (row.Status != ProviderOperationStatus.Pending) return row.Status;
            row = row with { Status = ProviderOperationStatus.Confirmed };
            rows[key] = row;
            Write(rows);
            return row.Status;
        });
    }

    public ProviderOperationSnapshot Snapshot(string key)
    {
        var status = Status(key);
        var row = Read().GetValueOrDefault(key);
        return row is null ? new(status, "", null, null, null) : new(status, row.Reference, row.OrderId, row.Amount, row.Currency);
    }

    public ProviderOperationStatus Refund(string paymentReference, decimal amount, string currency, string key, SimulatedRefundMode mode)
    {
        if (mode == SimulatedRefundMode.TemporarilyUnavailable) throw new IOException("Simulated refund provider is temporarily unavailable.");
        if (mode == SimulatedRefundMode.TimeoutBeforeProcessing) throw new TimeoutException("Simulated refund timeout before processing.");
        return WithProcessLock(refundPath, () =>
        {
            var rows = ReadRefunds();
            if (!rows.TryGetValue(key, out var prior))
            {
                var suffix = key.Length > 12 ? key[^12..] : key;
                prior = new(paymentReference, amount, currency,
                    mode == SimulatedRefundMode.ExplicitRejection ? ProviderOperationStatus.Rejected :
                        mode == SimulatedRefundMode.DelayedConfirmation ? ProviderOperationStatus.Pending : ProviderOperationStatus.Confirmed,
                    $"SIM-REFUND-{suffix}");
                rows[key] = prior;
                WriteRefunds(rows);
            }
            if (mode == SimulatedRefundMode.TimeoutAfterProcessing && prior.Status == ProviderOperationStatus.Confirmed)
                throw new TimeoutException("Simulated refund timeout after successful processing.");
            return prior.Status;
        });
    }

    public ProviderRefundSnapshot RefundSnapshot(string key)
    {
        var row = ReadRefunds().GetValueOrDefault(key);
        if (row?.Status == ProviderOperationStatus.Pending)
        {
            return WithProcessLock(refundPath, () =>
            {
                var rows = ReadRefunds();
                if (rows.TryGetValue(key, out var pending) && pending.Status == ProviderOperationStatus.Pending && pending.StatusChecks > 0)
                {
                    pending = pending with { Status = ProviderOperationStatus.Confirmed };
                    rows[key] = pending;
                    WriteRefunds(rows);
                    row = pending;
                }
                else if (pending is not null && pending.Status == ProviderOperationStatus.Pending)
                {
                    pending = pending with { StatusChecks = pending.StatusChecks + 1 };
                    rows[key] = pending;
                    WriteRefunds(rows);
                    row = pending;
                }
                return new ProviderRefundSnapshot(row.Status, row.Reference, row.PaymentReference, row.Amount, row.Currency);
            });
        }
        return row is null ? new(ProviderOperationStatus.Unknown, "", "", null, null) :
            new(row.Status, row.Reference, row.PaymentReference, row.Amount, row.Currency);
    }

    private Dictionary<string, StoredRefund> ReadRefunds()
    {
        lock (gate)
        {
            if (!File.Exists(refundPath)) return new(StringComparer.Ordinal);
            return JsonSerializer.Deserialize<Dictionary<string, StoredRefund>>(File.ReadAllText(refundPath)) ?? new(StringComparer.Ordinal);
        }
    }

    private void WriteRefunds(Dictionary<string, StoredRefund> rows)
    {
        lock (gate)
        {
            var directory = System.IO.Path.GetDirectoryName(refundPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = refundPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(rows));
            File.Move(temp, refundPath, true);
        }
    }

    private static T WithProcessLock<T>(string stateFile, Func<T> action)
    {
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(stateFile))));
        using var mutex = new Mutex(false, "Mimuk.SimulatedProvider." + digest);
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException("Timed out waiting for the local simulated provider state lock.");
            return action();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }

    private sealed record StoredPayment(Guid OrderId, decimal Amount, string Currency, string Reference, ProviderOperationStatus Status);
    private sealed record StoredRefund(string PaymentReference, decimal Amount, string Currency, ProviderOperationStatus Status, string Reference, int StatusChecks = 0);
}
