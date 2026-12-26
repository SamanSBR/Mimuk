using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Media;

public sealed class MediaService(MimukDbContext db, IActorContext actor, IMediaStorage storage, MediaProcessor processor)
{
    public async Task<MediaAsset> UploadAsync(Guid listingId, Stream stream, long length, CancellationToken ct = default)
    {
        var user = await actor.GetUserIdAsync();
        var listing = await db.Listings.Include(x => x.Seller).SingleOrDefaultAsync(x => x.Id == listingId, ct)
            ?? throw new KeyNotFoundException("Listing not found.");
        if (listing.Seller?.UserId != user) throw new UnauthorizedAccessException();
        if (await db.ListingMedia.CountAsync(x => x.ListingId == listingId, ct) >= 10) throw new DomainRuleException("Maximum 10 images.");
        var (width, height, variants) = await processor.ProcessAsync(stream, length, ct);
        var asset = new MediaAsset { OwnerId = user, StorageKey = Guid.NewGuid().ToString("N"), Width = width, Height = height, ByteCount = variants.Values.Sum(x => (long)x.Length) };
        try
        {
            foreach (var (name, bytes) in variants) await storage.WriteAsync(asset.StorageKey, name, bytes, ct);
            var position = await db.ListingMedia.Where(x => x.ListingId == listingId).MaxAsync(x => (int?)x.Position, ct) ?? -1;
            db.MediaAssets.Add(asset);
            db.ListingMedia.Add(new ListingMedia { ListingId = listingId, AssetId = asset.Id, Position = position + 1, IsCover = position < 0 });
            db.MediaAudit.Add(new MediaAudit { AssetId = asset.Id, ActorId = user, Action = "Uploaded" });
            await db.SaveChangesAsync(ct);
            return asset;
        }
        catch
        {
            await storage.DeleteAsync(asset.StorageKey, CancellationToken.None);
            throw;
        }
    }

    public async Task ReorderAsync(Guid listingId, IReadOnlyList<Guid> ordered, Guid coverId, CancellationToken ct = default)
    {
        var user = await actor.GetUserIdAsync();
        var listing = await db.Listings.Include(x => x.Seller).SingleAsync(x => x.Id == listingId, ct);
        if (listing.Seller?.UserId != user) throw new UnauthorizedAccessException();
        var links = await db.ListingMedia.Include(x => x.Asset).Where(x => x.ListingId == listingId).ToListAsync(ct);
        if (links.Count != ordered.Count || ordered.Distinct().Count() != ordered.Count || links.Any(x => !ordered.Contains(x.AssetId)) || !ordered.Contains(coverId))
            throw new DomainRuleException("Image order is incomplete.");
        if (listing.Status == ListingStatus.Published && links.Single(x => x.AssetId == coverId).Asset.Status != MediaStatus.Approved)
            throw new DomainRuleException("A public cover must be approved.");
        foreach (var link in links) { link.Position = -link.Position - 1; link.IsCover = false; }
        await db.SaveChangesAsync(ct);
        foreach (var link in links) { link.Position = ordered.ToList().IndexOf(link.AssetId); link.IsCover = link.AssetId == coverId; }
        await db.SaveChangesAsync(ct);
    }

    public async Task ModerateAsync(Guid assetId, bool approve, string? reason, CancellationToken ct = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException();
        var asset = await db.MediaAssets.SingleAsync(x => x.Id == assetId, ct);
        if (asset.Status != MediaStatus.Pending) throw new DomainRuleException("Image is not pending review.");
        if (!approve && string.IsNullOrWhiteSpace(reason)) throw new DomainRuleException("A rejection reason is required.");
        asset.Status = approve ? MediaStatus.Approved : MediaStatus.Rejected;
        asset.RejectionReason = approve ? null : reason!.Trim();
        db.MediaAudit.Add(new MediaAudit { AssetId = assetId, ActorId = await actor.GetUserIdAsync(), Action = approve ? "Approved" : "Rejected", Reason = asset.RejectionReason });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await db.MediaAssets.Include(x => x.Listings).SingleAsync(x => x.Id == assetId, ct);
        var user = await actor.GetUserIdAsync();
        if (asset.OwnerId != user && !await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException();
        if (asset.Listings.Count != 0) throw new DomainRuleException("Remove the image from its listing first.");
        asset.Status = MediaStatus.Removed;
        db.MediaAudit.Add(new MediaAudit { AssetId = assetId, ActorId = user, Action = "Removed" });
        await db.SaveChangesAsync(ct);
        await storage.DeleteAsync(asset.StorageKey, ct);
    }

    public async Task DetachAsync(Guid listingId, Guid assetId, CancellationToken ct = default)
    {
        var user = await actor.GetUserIdAsync();
        var listing = await db.Listings.Include(x => x.Seller).SingleAsync(x => x.Id == listingId, ct);
        if (listing.Seller?.UserId != user && !await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException();
        var link = await db.ListingMedia.Include(x => x.Asset).SingleAsync(x => x.ListingId == listingId && x.AssetId == assetId, ct);
        db.ListingMedia.Remove(link);
        var remaining = await db.ListingMedia.Where(x => x.ListingId == listingId && x.AssetId != assetId).OrderBy(x => x.Position).ToListAsync(ct);
        if (link.IsCover && remaining.Count != 0) remaining[0].IsCover = true;
        await db.SaveChangesAsync(ct);
    }
}
