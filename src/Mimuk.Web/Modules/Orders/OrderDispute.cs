using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Orders;

public sealed class OrderDispute
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public MarketplaceOrder? Order { get; set; }
    public Guid BuyerId { get; set; }
    public DisputeReason Reason { get; set; }
    public OrderDisputeStatus Status { get; set; } = OrderDisputeStatus.Open;
    public DateTimeOffset OpenedAtUtc { get; set; }
    public Guid OpenedByUserId { get; set; }
    public Guid? ResolutionRequestedByUserId { get; set; }
    public DateTimeOffset? ResolutionRequestedAtUtc { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public DateTimeOffset? ResolvedAtUtc { get; set; }
    public string? ResolutionReason { get; set; }
    public ICollection<OrderDisputeMessage> Messages { get; set; } = new List<OrderDisputeMessage>();
}

public sealed class OrderDisputeMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DisputeId { get; set; }
    public OrderDispute? Dispute { get; set; }
    public Guid ActorUserId { get; set; }
    public DisputeMessageRole Role { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string Explanation { get; set; } = "";
}
