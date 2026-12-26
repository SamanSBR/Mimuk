using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Sellers;

public sealed class SellerProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public ApplicationUser? User { get; set; }
    public Guid? PictureId { get; set; }
    public string StoreName { get; set; } = "";
    public string Description { get; set; } = "";
    public SellerStatus Status { get; set; } = SellerStatus.PendingReview;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
