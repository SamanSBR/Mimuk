using Microsoft.AspNetCore.Components;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Messaging;

namespace Mimuk.Web.Components.Shared;

public abstract class ChatView : ComponentBase, IDisposable
{
    [Inject] protected MessagingService Chat { get; set; } = null!;
    [Inject] private ChatCircuit Circuit { get; set; } = null!;
    [Inject] private IActorContext Actor { get; set; } = null!;
    [Inject] private ILogger<ChatView> Log { get; set; } = null!;
    protected Guid Me;
    protected bool Disposed, Offline;
    private bool loading, queued;
    public static string T(string en, string fa) => System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("fa") ? fa : en;
    protected static string Status(ThreadInfo row) => row.Status switch
    {
        ListingStatus.Published => T("Available", "موجود"),
        ListingStatus.Reserved => T("Reserved", "رزرو شده"),
        ListingStatus.Sold => T("Sold", "فروخته شده"),
        _ => T("Unavailable", "در دسترس نیست")
    };

    protected override async Task OnInitializedAsync()
    {
        Me = await Actor.GetUserIdAsync();
        if (Disposed) return;
        if (RendererInfo.IsInteractive)
        {
            Circuit.Listen(Me);
            Circuit.Refresh += Invalidate;
        }
        await RefreshAsync();
    }

    private void Invalidate() => _ = InvokeAsync(RefreshAsync);
    protected abstract Task LoadAsync();

    protected async Task RefreshAsync()
    {
        queued = true;
        if (loading) return;
        loading = true;
        while (queued && !Disposed)
        {
            queued = false;
            try { await LoadAsync(); Offline = false; }
            catch (Exception ex) { Offline = true; Log.LogWarning(ex, "Unable to refresh messaging"); }
            if (!Disposed) StateHasChanged();
        }
        loading = false;
    }

    public virtual void Dispose()
    {
        Disposed = true;
        Circuit.Refresh -= Invalidate;
    }
}
