using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Infrastructure;
using System.Text.RegularExpressions;

namespace Mimuk.Web.Modules.Media;

public interface IMediaStorage
{
    Task WriteAsync(string key, string variant, byte[] bytes, CancellationToken cancellationToken);
    Task<Stream> OpenReadAsync(string key, string variant, CancellationToken cancellationToken);
}

public sealed class LocalMediaStorage(IConfiguration configuration, IWebHostEnvironment environment) : IMediaStorage
{
    private readonly string root = Path.GetFullPath(configuration["Media:Root"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "media"));

    private string AssetPath(string key, string variant)
    {
        if (key.Length != 32 || !key.All(Uri.IsHexDigit) || !MediaProcessor.Sizes.ContainsKey(variant))
            throw new ArgumentException("Invalid media identifier.");
        var web = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot")));
        if (root.Equals(web, StringComparison.OrdinalIgnoreCase) || root.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Private storage must be outside wwwroot.");
        foreach (var dir in new[] { root, Path.Combine(root, key[..2]), Path.Combine(root, key[..2], key) })
            if (new DirectoryInfo(dir).LinkTarget != null) throw new IOException("Unsafe media path.");
        var path = Path.Combine(root, key[..2], key, variant + ".webp");
        if (new FileInfo(path).LinkTarget != null) throw new IOException("Unsafe media file.");
        return path;
    }
    public async Task WriteAsync(string key, string variant, byte[] bytes, CancellationToken cancellationToken)
    {
        var path = AssetPath(key, variant);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var marker = Path.Combine(Path.GetDirectoryName(path)!, ".mimuk-upload");
        if (new FileInfo(marker).LinkTarget != null) throw new IOException("Unsafe marker.");
        if (!File.Exists(marker)) await File.WriteAllTextAsync(marker, key, cancellationToken);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
        File.Move(temporary, path);
    }
    public Task<Stream> OpenReadAsync(string key, string variant, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(File.OpenRead(AssetPath(key, variant)));

    public async Task<List<string>> InspectAsync(MimukDbContext db, CancellationToken ct = default)
    {
        var warnings = new List<string>();
        var records = await db.MediaAssets.Where(a => a.Status != MediaStatus.Removed || a.Listings.Any())
            .Select(a => new { a.Id, a.Status, a.StorageKey, a.ByteCount, Linked = a.Listings.Any() }).ToListAsync(ct);
        foreach (var asset in records)
        {
            if ((asset.Status == MediaStatus.Removed && asset.Linked) || (asset.Status is MediaStatus.Pending or MediaStatus.Approved && !asset.Linked))
                warnings.Add($"Review listing links for {asset.Id} ({asset.Status})");
            try
            {
                var files = MediaProcessor.Sizes.Keys.Select(v => new FileInfo(AssetPath(asset.StorageKey, v))).ToList();
                if (files.Any(f => !f.Exists || f.Length == 0) || files.Sum(f => f.Length) != asset.ByteCount)
                    warnings.Add($"Missing or incomplete variants for {asset.Id}");
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                warnings.Add($"Cannot inspect {asset.Id}");
            }
        }
        return warnings;
    }

    // Only directories marked by this uploader are eligible. Never recursively delete.
    public async Task<List<string>> CleanupAsync(MimukDbContext db, bool apply = false, CancellationToken ct = default)
    {
        var report = new List<string>();
        if (!Directory.Exists(root)) return report;
        var cutoff = DateTime.UtcNow.AddDays(-1);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var shard in Directory.EnumerateDirectories(root, "??", options))
        foreach (var dir in Directory.EnumerateDirectories(shard, "*", options))
        {
            var key = Path.GetFileName(dir);
            if (!Guid.TryParseExact(key, "N", out var reservation) || Path.GetFileName(shard) != key[..2]) continue;
            var expected = Path.GetDirectoryName(AssetPath(key, "thumb"));
            if (expected != dir) continue;
            var marker = new FileInfo(Path.Combine(dir, ".mimuk-upload"));
            if (!marker.Exists || marker.LinkTarget != null || marker.Length != 32 || marker.LastWriteTimeUtc >= cutoff) continue;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await MediaService.LockAsync(db, ct);
            if (!File.Exists(marker.FullName) || await File.ReadAllTextAsync(marker.FullName, ct) != key) continue;
            var started = await db.MediaAudit.AsNoTracking().SingleOrDefaultAsync(a =>
                a.Id == reservation && a.Action == "UploadStarted", ct);
            if (started == null) continue;
            var record = await db.MediaAssets.AsNoTracking().SingleOrDefaultAsync(a => a.StorageKey == key, ct);
            if (record == null)
            {
                if (await db.MediaAudit.AnyAsync(a => a.AssetId == started.AssetId && a.Action == "Uploaded", ct)) continue;
            }
            else if (record.Id != started.AssetId || record.Status != MediaStatus.Removed ||
                await db.ListingMedia.AnyAsync(l => l.AssetId == record.Id, ct)) continue;
            var files = new DirectoryInfo(dir).GetFileSystemInfos().Where(f => f.Name != marker.Name).ToArray();
            if (files.Any(f => f is not FileInfo || f.LinkTarget != null || f.LastWriteTimeUtc >= cutoff ||
                !Regex.IsMatch(f.Name, @"\A(thumb|card|detail|large)\.webp(\.[a-f0-9]{32}\.tmp)?\z"))) continue;
            report.Add(key);
            if (apply)
            {
                foreach (var file in files) file.Delete();
                marker.Delete();
                Directory.Delete(dir);
            }
            await tx.CommitAsync(ct);
        }
        return report;
    }
}
