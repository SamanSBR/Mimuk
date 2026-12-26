using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Mimuk.Web.Modules.Messaging;

// Invalidation only. No user content or authorization decisions travel on the bus.
public sealed class ChatNotifications
{
    internal event Action<Guid, Guid>? Changed;
    public void Publish(Guid first, Guid second) => Changed?.Invoke(first, second);
}

public sealed class ChatCircuit(ChatNotifications bus) : CircuitHandler, IDisposable
{
    public event Action? Refresh;
    private Guid user;
    private volatile bool connected;

    public void Listen(Guid me)
    {
        if (user == me) return;
        user = me;
        bus.Changed += OnChange;
    }

    private void OnChange(Guid a, Guid b)
    {
        if (connected && (a == user || b == user)) Refresh?.Invoke();
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        connected = true;
        Refresh?.Invoke();
        return Task.CompletedTask;
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        connected = false;
        return Task.CompletedTask;
    }

    public void Dispose() => bus.Changed -= OnChange;
}
