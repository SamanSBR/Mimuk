namespace Mimuk.Web.Modules.Media;

public interface IMediaStorage
{
    Task WriteAsync(string key, string variant, byte[] bytes, CancellationToken cancellationToken);
    Task<Stream> OpenReadAsync(string key, string variant, CancellationToken cancellationToken);
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public sealed class LocalMediaStorage(IConfiguration configuration, IWebHostEnvironment environment) : IMediaStorage
{
    private readonly string root = Path.GetFullPath(configuration["Media:Root"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "media"));
    private static readonly HashSet<string> Variants = ["thumb", "card", "detail", "large"];
    private string AssetPath(string key, string variant)
    {
        if (key.Length != 32 || !key.All(Uri.IsHexDigit) || !Variants.Contains(variant))
            throw new ArgumentException("Invalid media identifier.");
        return Path.Combine(root, key[..2], key, variant + ".webp");
    }
    public async Task WriteAsync(string key, string variant, byte[] bytes, CancellationToken cancellationToken)
    {
        var path = AssetPath(key, variant);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
        File.Move(temporary, path, true);
    }
    public Task<Stream> OpenReadAsync(string key, string variant, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(File.OpenRead(AssetPath(key, variant)));
    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(AssetPath(key, "thumb"))!;
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        return Task.CompletedTask;
    }
}
