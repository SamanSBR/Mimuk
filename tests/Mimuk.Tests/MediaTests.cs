using Npgsql;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Mimuk.Web.Infrastructure;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Media;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Tests;

public class MediaProcessorTests
{
    internal static byte[] Chart => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "chart.png"));

    [Fact]
    public async Task Progress_stream_reports_monotonic_percentages_through_completion()
    {
        var updates=new List<int>();
        await using var stream=new ProgressReadStream(new MemoryStream(new byte[101]),101,p=>{updates.Add(p);return Task.CompletedTask;});
        await stream.CopyToAsync(Stream.Null);
        Assert.NotEmpty(updates);
        Assert.Equal(100,updates[^1]);
        Assert.Equal(updates.Order(),updates);
    }

    [Fact]
    public async Task Rejects_invalid_truncated_unsupported_and_oversize_inputs()
    {
        var processor = new MediaProcessor();
        foreach (var bytes in new[] { "bad"u8.ToArray(), "GIF89a0000000000"u8.ToArray(), Chart[..40] })
            await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(new MemoryStream(bytes), bytes.Length, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(Stream.Null, MediaProcessor.MaxBytes + 1, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => processor.ProcessAsync(new MemoryStream(Chart), 100, default));
    }

    [Fact]
    public async Task Generates_four_decodable_webp_sizes()
    {
        var processor = new MediaProcessor();
        var result = await processor.ProcessAsync(new MemoryStream(Chart), Chart.Length, default);
        Assert.Equal((640, 360), (result.Width, result.Height));
        Assert.Equal(4, result.Variants.Count);
        foreach (var (name, width) in new[] { ("thumb",160), ("card",480), ("detail",640), ("large",640) })
        {
            var bytes = result.Variants[name];
            Assert.True(bytes.AsSpan(8,4).SequenceEqual("WEBP"u8));
            var decoded = await processor.ProcessAsync(new MemoryStream(bytes), bytes.Length, default);
            Assert.Equal(width, decoded.Width);
        }
    }
}

public sealed partial class PostgresTests
{
    private sealed class MediaActor(Guid id, bool admin = false) : IActorContext
    {
        public Task<Guid> GetUserIdAsync() => Task.FromResult(id);
        public Task<bool> IsAdministratorAsync() => Task.FromResult(admin);
    }

    [PostgresFact]
    public async Task Independent_listing_uploads_report_throughput_and_observed_lock_waits()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            using var scope=app.Services.CreateScope();var options=scope.ServiceProvider.GetRequiredService<DbContextOptions<MimukDbContext>>();
            await using var db=new MimukDbContext(options);await db.Database.MigrateAsync();var owner=Guid.NewGuid();var seller=new SellerProfile{User=new ApplicationUser{Id=owner},Status=SellerStatus.Approved};var category=new CatalogCategory{Name="Perf",Slug="perf"};
            var listings=Enumerable.Range(0,4).Select(i=>new Listing{Seller=seller,Category=category,Title=$"Perf {i} {Guid.NewGuid():N}",Description="Perf",Condition="New",Price=1,Currency="EUR",Status=ListingStatus.Draft}).ToArray();db.Add(seller);db.Add(category);db.AddRange(listings);await db.SaveChangesAsync();
            var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Media:Root",root.FullName}}).Build();var storage=new LocalMediaStorage(cfg,app.Environment);var service=new MediaService(options,new MediaActor(owner),storage,new());var bytes=MediaProcessorTests.Chart;
            using var monitor=new NpgsqlConnection(db.Database.GetConnectionString());await monitor.OpenAsync();var sw=System.Diagnostics.Stopwatch.StartNew();var tasks=listings.Select(l=>service.UploadAsync(l.Id,Guid.NewGuid(),new MemoryStream(bytes),bytes.Length)).ToArray();var waits=0;var max=0;
            while(tasks.Any(t=>!t.IsCompleted)){await using var cmd=new NpgsqlCommand("select count(*) from pg_stat_activity where datname=current_database() and pid<>pg_backend_pid() and wait_event_type='Lock'",monitor);var count=Convert.ToInt32(await cmd.ExecuteScalarAsync());if(count>0){waits++;max=Math.Max(max,count);}await Task.Delay(2);}
            await Task.WhenAll(tasks);sw.Stop();Console.WriteLine($"MEDIA_PERF independent_uploads=4 elapsed_ms={sw.Elapsed.TotalMilliseconds:F1} observed_lock_samples={waits} max_waiting_sessions={max}");Assert.Equal(4,await db.ListingMedia.CountAsync());
        }
        finally{root.Delete(true);}
    }

    [PostgresFact]
    public async Task Moderation_replacement_and_recovery_use_private_storage()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var scope = app.Services.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<MimukDbContext>>();
            await using var db = new MimukDbContext(options);
            await db.Database.MigrateAsync();
            var owner = Guid.NewGuid();
            var listing = new Listing {
                Seller = new SellerProfile { User = new ApplicationUser { Id = owner }, Status = SellerStatus.Approved },
                Category = new CatalogCategory { Name = "Art", Slug = "art" }, Title = "Chart", Status = ListingStatus.Published
            };
            db.Add(listing);
            await db.SaveChangesAsync();
            var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
            config["Media:Root"] = root.FullName;
            var storage = new LocalMediaStorage(config, app.Environment);
            var seller = new MediaService(options, new MediaActor(owner), storage, new());
            var admin = new MediaService(options, new MediaActor(Guid.NewGuid(), true), storage, new());
            var buyer = new MediaService(options, new MediaActor(Guid.NewGuid()), storage, new());
            var png = MediaProcessorTests.Chart;
            Task<MediaAsset> Upload(MediaService service) => service.UploadAsync(listing.Id, new MemoryStream(png), png.Length);
            Task<IResult> Read(Guid id, string variant) => MediaAccess.PublicAsync(id, variant, db, storage, new DefaultHttpContext());
            async Task Hidden(Guid id)
            {
                foreach (var variant in new[] { "thumb", "card", "detail", "large" })
                    Assert.IsType<NotFound>(await Read(id, variant));
            }
            async Task Visible(Guid id)
            {
                var response = Assert.IsType<FileStreamHttpResult>(await Read(id, "card"));
                await response.FileStream.DisposeAsync();
            }

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Upload(buyer));
            var first = await Upload(seller);
            var retryKey=Guid.NewGuid();
            var retryOne=await seller.UploadAsync(listing.Id,retryKey,new MemoryStream(png),png.Length);
            var retryTwo=await seller.UploadAsync(listing.Id,retryKey,new MemoryStream(png),png.Length);
            Assert.Equal(retryOne.Id,retryTwo.Id);
            await seller.DetachAsync(listing.Id,retryOne.Id);
            await admin.RemoveAsync(retryOne.Id);
            Assert.Equal(owner, first.OwnerId);
            await Hidden(first.Id);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => buyer.RemoveAsync(first.Id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => buyer.ReorderAsync(listing.Id, [first.Id], first.Id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => seller.ModerateAsync(first.Id, true, null));
            var http = new DefaultHttpContext();
            Assert.IsType<NotFound>(await MediaAccess.PreviewAsync(first.Id, "card", db, storage, http));
            http.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,owner.ToString())],"test"));
            var ownerPreview=Assert.IsType<FileStreamHttpResult>(await MediaAccess.OwnerPreviewAsync(first.Id,"card",db,storage,http));
            await ownerPreview.FileStream.DisposeAsync();
            http.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,Guid.NewGuid().ToString())],"test"));
            Assert.IsType<NotFound>(await MediaAccess.OwnerPreviewAsync(first.Id,"card",db,storage,http));
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Administrator")], "test"));
            var preview = Assert.IsType<FileStreamHttpResult>(await MediaAccess.PreviewAsync(first.Id, "card", db, storage, http));
            Assert.Contains("no-store", http.Response.Headers.CacheControl.ToString());
            await preview.FileStream.DisposeAsync();
            await admin.ModerateAsync(first.Id, true, null);
            await Visible(first.Id);
            var second = await Upload(seller);
            await admin.ModerateAsync(second.Id, true, null);
            await seller.ReorderAsync(listing.Id, [second.Id, first.Id], second.Id);
            var ordered = await db.ListingMedia.AsNoTracking().Where(x=>x.ListingId==listing.Id).OrderBy(x=>x.Position).ToListAsync();
            Assert.Equal(second.Id, ordered[0].AssetId);
            Assert.True(ordered[0].IsCover);
            await seller.DetachAsync(listing.Id, second.Id);
            Assert.True((await db.ListingMedia.AsNoTracking().SingleAsync(x=>x.AssetId==first.Id)).IsCover);
            var pendingCover=await Upload(seller);
            await seller.ReorderAsync(listing.Id,[first.Id,pendingCover.Id],pendingCover.Id);
            Assert.True((await db.ListingMedia.AsNoTracking().SingleAsync(x=>x.AssetId==pendingCover.Id)).IsRequestedCover);
            Assert.True((await db.ListingMedia.AsNoTracking().SingleAsync(x=>x.AssetId==first.Id)).IsCover);
            await admin.ModerateAsync(pendingCover.Id,true,null);
            Assert.True((await db.ListingMedia.AsNoTracking().SingleAsync(x=>x.AssetId==pendingCover.Id)).IsCover);
            await seller.DetachAsync(listing.Id,pendingCover.Id);
            Task<MediaAsset> Replace() => seller.ReplaceAsync(listing.Id, first.Id, new MemoryStream(png), png.Length);
            var rejected = await Replace();
            await Visible(first.Id);
            await Hidden(rejected.Id);
            await Assert.ThrowsAsync<DomainRuleException>(() => admin.ModerateAsync(rejected.Id, false, " "));
            await admin.ModerateAsync(rejected.Id, false, "Blur");
            await Hidden(rejected.Id);
            await Visible(first.Id);
            var replacement = await Replace();
            var path = Path.Combine(root.FullName, replacement.StorageKey[..2], replacement.StorageKey, "detail.webp");
            File.Move(path, path + ".saved");
            Assert.Single(await storage.InspectAsync(db));
            await Assert.ThrowsAsync<FileNotFoundException>(() => admin.ModerateAsync(replacement.Id, true, null));
            await Visible(first.Id);
            File.Move(path + ".saved", path);
            Assert.Empty(await storage.InspectAsync(db));
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE media_audit ADD CONSTRAINT fail_swap CHECK (\"Action\" <> 'Approved') NOT VALID");
            await Assert.ThrowsAsync<DbUpdateException>(() => admin.ModerateAsync(replacement.Id, true, null));
            await Visible(first.Id);
            await Hidden(replacement.Id);
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE media_audit DROP CONSTRAINT fail_swap");
            await admin.ModerateAsync(replacement.Id, true, null);
            await Hidden(first.Id);
            await Visible(replacement.Id);
            Assert.True((await db.ListingMedia.AsNoTracking().SingleAsync(x=>x.AssetId==replacement.Id)).IsCover);
            await Assert.ThrowsAsync<DomainRuleException>(() => admin.ModerateAsync(first.Id, true, null));

            listing.Status = ListingStatus.Reserved;
            await db.SaveChangesAsync();
            await Hidden(replacement.Id);
            listing.Status = ListingStatus.Published;
            await db.SaveChangesAsync();
            await Visible(replacement.Id);

            // Force a real transaction failure after variant writes.
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE media_audit ADD CONSTRAINT fail_upload CHECK (\"Action\" <> 'Uploaded') NOT VALID");
            await Assert.ThrowsAsync<DbUpdateException>(() => Upload(seller));
            Assert.Equal(6, await db.MediaAssets.CountAsync());
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE media_audit DROP CONSTRAINT fail_upload");
            var interrupted = Guid.NewGuid().ToString("N");
            var foreign = Guid.NewGuid().ToString("N");
            await storage.WriteAsync(foreign, "thumb", png, default);
            db.MediaAudit.Add(new MediaAudit { Id = Guid.Parse(interrupted), Action = "UploadStarted",
                AssetId = Guid.NewGuid(), ActorId = owner });
            await db.SaveChangesAsync();
            await storage.WriteAsync(interrupted, "thumb", png, default);
            Assert.Empty(await storage.CleanupAsync(db, true));
            foreach (var file in root.GetFiles("*", SearchOption.AllDirectories)) file.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);
            var report = await storage.CleanupAsync(db);
            Assert.Equal(6, report.Count);
            Assert.Contains(interrupted, report);
            Assert.DoesNotContain(foreign, report);
            Assert.Contains(first.StorageKey, report);
            Assert.DoesNotContain(replacement.StorageKey, report);
            Assert.Equal(report.Order(), (await storage.CleanupAsync(db, true)).Order());
            Assert.Empty(await storage.CleanupAsync(db, true));
            await Visible(replacement.Id);
            await admin.RemoveAsync(replacement.Id);
            await Hidden(replacement.Id);
            Assert.IsType<NotFound>(await MediaAccess.PreviewAsync(replacement.Id, "card", db, storage, http));
            // Even a contradictory, removed-but-linked record must be protected.
            var staleLink = new ListingMedia { AssetId = replacement.Id, ListingId = listing.Id };
            db.ListingMedia.Add(staleLink);
            await db.SaveChangesAsync();
            Assert.Single(await storage.InspectAsync(db));
            Assert.Empty(await storage.CleanupAsync(db, true));
            db.ListingMedia.Remove(staleLink);
            await db.SaveChangesAsync();
            Assert.Equal(replacement.StorageKey, Assert.Single(await storage.CleanupAsync(db, true)));
            Assert.Equal(rejected.Id,Assert.Single(await db.ListingMedia.Select(x=>x.AssetId).ToListAsync()));
        }
        finally { root.Delete(true); }
    }
}
