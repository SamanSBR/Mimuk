namespace Mimuk.Web.Modules.Media;

public enum MediaStatus { Pending, Approved, Rejected, Removed }
public sealed class MediaAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid ClientUploadId { get; set; }
    public Guid? ReplacesAssetId { get; set; }
    public string StorageKey { get; set; } = "";
    public string ContentType { get; set; } = "image/webp";
    public int Width { get; set; }
    public int Height { get; set; }
    public long ByteCount { get; set; }
    public MediaStatus Status { get; set; } = MediaStatus.Pending;
    public string? RejectionReason { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<ListingMedia> Listings { get; set; } = [];
}
public sealed class ListingMedia
{
    public Guid ListingId { get; set; }
    public Guid AssetId { get; set; }
    public MediaAsset Asset { get; set; } = null!;
    public int Position { get; set; }
    public bool IsCover { get; set; }
    public bool IsRequestedCover { get; set; }
}
public sealed class MediaAudit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AssetId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string? Reason { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
