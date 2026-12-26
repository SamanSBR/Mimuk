using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Marketplace;

namespace Mimuk.Web.Modules.Media;

public static class MediaAccess
{
    public static async Task<IResult> OwnerPreviewAsync(Guid id,string variant,MimukDbContext db,IMediaStorage storage,HttpContext context)
    {
        if(context.User.Identity?.IsAuthenticated != true)return Results.NotFound();
        if(!Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var user))return Results.NotFound();
        return await ReadAsync(id,variant,db.MediaAssets.Where(a=>a.Status!=MediaStatus.Removed&&
            (a.OwnerId==user||context.User.IsInRole("Administrator"))&&a.Listings.Any(l=>l.ListingId!=Guid.Empty)),storage,context);
    }
    public static Task<IResult> PublicAsync(Guid id, string variant, MimukDbContext db, IMediaStorage storage, HttpContext context) =>
        ReadAsync(id, variant, db.MediaAssets.Where(a => a.Status == MediaStatus.Approved &&
            a.Listings.Any(link => db.Listings.Any(l => l.Id == link.ListingId && l.Status == ListingStatus.Published &&
                l.Seller!.Status == SellerStatus.Approved && l.Seller.UserId == a.OwnerId))), storage, context);

    public static Task<IResult> PreviewAsync(Guid id, string variant, MimukDbContext db, IMediaStorage storage, HttpContext context) =>
        context.User.IsInRole("Administrator")
            ? ReadAsync(id, variant, db.MediaAssets.Where(a => a.Status != MediaStatus.Removed), storage, context)
            : Task.FromResult(Results.NotFound());

    private static async Task<IResult> ReadAsync(Guid id, string variant, IQueryable<MediaAsset> allowed,
        IMediaStorage storage, HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        if (!MediaProcessor.Sizes.ContainsKey(variant)) return Results.NotFound();
        var key = await allowed.Where(a => a.Id == id).Select(a => a.StorageKey).SingleOrDefaultAsync(context.RequestAborted);
        if (key == null) return Results.NotFound();
        try { return Results.File(await storage.OpenReadAsync(key, variant, context.RequestAborted), "image/webp"); }
        catch (IOException) { return Results.NotFound(); }
    }
}
