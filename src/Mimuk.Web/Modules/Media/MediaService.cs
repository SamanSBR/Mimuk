using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Media;

public sealed class MediaService(DbContextOptions<MimukDbContext> options, IActorContext actor, IMediaStorage storage, MediaProcessor processor)
{
    // Keep failed writes and stale entities out of the Blazor circuit's change tracker.
    private static async Task RequireOwner(MimukDbContext db, Guid id, Guid user, CancellationToken ct)
    {
        if (!await db.Listings.AnyAsync(x => x.Id == id && x.Seller!.UserId == user &&
            x.Seller.Status == SellerStatus.Approved, ct)) throw new UnauthorizedAccessException();
    }

    internal static Task LockAsync(MimukDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("LOCK TABLE listing_media, media_assets IN SHARE ROW EXCLUSIVE MODE", ct);

    public Task<MediaAsset> UploadAsync(Guid listingId, Stream stream, long length, CancellationToken ct = default) =>
        UploadCore(listingId, null, stream, length, ct);

    public Task<MediaAsset> ReplaceAsync(Guid listingId, Guid original, Stream stream, long length, CancellationToken ct = default) =>
        UploadCore(listingId, original, stream, length, ct);

    private async Task<MediaAsset> UploadCore(Guid listingId, Guid? original, Stream stream, long length, CancellationToken ct)
    {
        var user = await actor.GetUserIdAsync();
        await using var db = new MimukDbContext(options);
        await RequireOwner(db, listingId, user, ct);
        if (original.HasValue && !await db.ListingMedia.AnyAsync(x => x.ListingId == listingId &&
            x.AssetId == original && x.Asset.OwnerId == user && x.Asset.Status == MediaStatus.Approved, ct))
            throw new DomainRuleException("Select an approved photo on this listing.");
        var (width, height, variants) = await processor.ProcessAsync(stream, length, ct);
        var asset = new MediaAsset { OwnerId = user, StorageKey = Guid.NewGuid().ToString("N"), Width = width,
            Height = height, ByteCount = variants.Values.Sum(x => (long)x.Length), ReplacesAssetId = original };
        // A durable reservation ties interrupted filesystem writes to this database.
        db.MediaAudit.Add(new MediaAudit { Id = Guid.ParseExact(asset.StorageKey, "N"),
            AssetId = asset.Id, ActorId = user, Action = "UploadStarted" });
        await db.SaveChangesAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        await RequireOwner(db, listingId, user, ct);
        var links = await db.ListingMedia.Include(x => x.Asset).Where(x => x.ListingId == listingId).ToListAsync(ct);
        if (original.HasValue)
        {
            if (!links.Any(x => x.AssetId == original && x.Asset.Status == MediaStatus.Approved && x.Asset.OwnerId == user)
                || links.Any(x => x.Asset.ReplacesAssetId == original && x.Asset.Status == MediaStatus.Pending))
                throw new DomainRuleException("Select an approved photo without a pending replacement.");
        }
        else if (links.Count(x => x.Asset.Status == MediaStatus.Approved ||
            (x.Asset.Status == MediaStatus.Pending && x.Asset.ReplacesAssetId == null)) >= 10)
            throw new DomainRuleException("Maximum 10 images.");

        // A crash or uncertain commit leaves private files for the delayed sweep.
        foreach (var (name, bytes) in variants) await storage.WriteAsync(asset.StorageKey, name, bytes, ct);
        db.MediaAssets.Add(asset);
        db.ListingMedia.Add(new ListingMedia { ListingId = listingId, AssetId = asset.Id,
            Position = links.Select(x => x.Position).DefaultIfEmpty(-1).Max() + 1, IsCover = links.Count == 0 });
        Audit(db, asset, user, "Uploaded");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return asset;
    }

    private static void Audit(MimukDbContext db, MediaAsset asset, Guid user, string action) =>
        db.MediaAudit.Add(new MediaAudit { AssetId = asset.Id, ActorId = user, Action = action,
            Reason = action == "Rejected" ? asset.RejectionReason : null });

    public async Task ReorderAsync(Guid listingId, IReadOnlyList<Guid> ordered, Guid coverId, CancellationToken ct = default)
    {
        var user = await actor.GetUserIdAsync();
        await using var db = new MimukDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        await RequireOwner(db, listingId, user, ct);
        var links = await db.ListingMedia.Include(x => x.Asset).Where(x => x.ListingId == listingId).ToListAsync(ct);
        if (links.Count != ordered.Count || ordered.Distinct().Count() != ordered.Count ||
            links.Any(x => x.Asset.OwnerId != user || !ordered.Contains(x.AssetId)) || !ordered.Contains(coverId))
            throw new DomainRuleException("Image order is incomplete.");
        var cover = links.Single(x => x.AssetId == coverId).Asset;
        if (cover.Status != MediaStatus.Approved && (cover.ReplacesAssetId != null ||
            await db.Listings.AnyAsync(x => x.Id == listingId && x.Status == ListingStatus.Published, ct)))
            throw new DomainRuleException("A public cover must be approved.");
        foreach (var link in links) { link.Position = -link.Position - 1; link.IsCover = false; }
        await db.SaveChangesAsync(ct);
        foreach (var link in links) { link.Position = ordered.ToList().IndexOf(link.AssetId); link.IsCover = link.AssetId == coverId; }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task ModerateAsync(Guid assetId, bool approve, string? reason, CancellationToken ct = default)
    {
        if (!await actor.IsAdministratorAsync()) throw new UnauthorizedAccessException();
        var user = await actor.GetUserIdAsync();
        await using var db = new MimukDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var asset = await db.MediaAssets.Include(x => x.Listings).SingleAsync(x => x.Id == assetId, ct);
        if (asset.Status != MediaStatus.Pending) throw new DomainRuleException("Image is not pending review.");
        if (!approve && (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500))
            throw new DomainRuleException("Enter a rejection reason of up to 500 characters.");
        if (approve)
        {
            if (asset.Listings.Count != 1) throw new DomainRuleException("Check listing association.");
            var link = asset.Listings.Single();
            await RequireOwner(db, link.ListingId, asset.OwnerId, ct);
            long bytes = 0;
            foreach (var name in MediaProcessor.Sizes.Keys)
            {
                await using var file = await storage.OpenReadAsync(asset.StorageKey, name, ct);
                bytes += file.Length;
                if (file.Length == 0) throw new InvalidDataException("Missing image data.");
            }
            if (bytes != asset.ByteCount) throw new InvalidDataException("Incomplete image data.");
            if (asset.ReplacesAssetId is Guid original)
            {
                var old = await db.MediaAssets.Include(x => x.Listings).SingleAsync(x => x.Id == original, ct);
                if (old.OwnerId != asset.OwnerId || old.Status != MediaStatus.Approved ||
                    old.Listings.Count != 1 || old.Listings.Single().ListingId != link.ListingId)
                    throw new DomainRuleException("The original photo is no longer available.");
                var slot = old.Listings.Single();
                db.ListingMedia.Remove(slot);
                old.Status = MediaStatus.Removed;
                Audit(db, old, user, "Removed");
                await db.SaveChangesAsync(ct);
                link.Position = slot.Position;
                link.IsCover = slot.IsCover;
            }
        }
        else await Unlink(db, asset.Listings.ToArray(), ct);
        asset.Status = approve ? MediaStatus.Approved : MediaStatus.Rejected;
        asset.RejectionReason = approve ? null : reason!.Trim();
        Audit(db, asset, user, asset.Status.ToString());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task Unlink(MimukDbContext db, ListingMedia[] links, CancellationToken ct)
    {
        db.ListingMedia.RemoveRange(links);
        await db.SaveChangesAsync(ct);
        foreach (var link in links.Where(x => x.IsCover))
        {
            var next = await db.ListingMedia.Where(x => x.ListingId == link.ListingId && x.Asset.Status == MediaStatus.Approved)
                .OrderBy(x => x.Position).FirstOrDefaultAsync(ct);
            if (next != null) next.IsCover = true;
        }
    }

    public Task RemoveAsync(Guid assetId, CancellationToken ct = default) => RemoveCore(null, assetId, ct);
    public Task DetachAsync(Guid listingId, Guid assetId, CancellationToken ct = default) => RemoveCore(listingId, assetId, ct);

    private async Task RemoveCore(Guid? listingId, Guid assetId, CancellationToken ct)
    {
        var user = await actor.GetUserIdAsync();
        await using var db = new MimukDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var asset = await db.MediaAssets.Include(x => x.Listings).SingleAsync(x => x.Id == assetId, ct);
        var links = asset.Listings.Where(x => listingId == null || x.ListingId == listingId).ToArray();
        if (!await actor.IsAdministratorAsync())
        {
            if (asset.OwnerId != user) throw new UnauthorizedAccessException();
            foreach (var link in links) await RequireOwner(db, link.ListingId, user, ct);
        }
        if (asset.Status == MediaStatus.Removed || (listingId != null && links.Length == 0)) return;
        var last = links.Length == asset.Listings.Count;
        await Unlink(db, links, ct);
        if (last) asset.Status = MediaStatus.Removed;
        Audit(db, asset, user, last ? "Removed" : "Detached");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
