using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace Mimuk.Web.Modules.Media;

public sealed class MediaProcessor
{
    public const long MaxBytes = 10 * 1024 * 1024;
    public const int MaxPixels = 24_000_000;
    private static readonly Dictionary<string, int> Sizes = new() { ["thumb"] = 160, ["card"] = 480, ["detail"] = 1200, ["large"] = 1920 };
    public async Task<(int Width, int Height, Dictionary<string, byte[]> Variants)> ProcessAsync(Stream input, long length, CancellationToken cancellationToken)
    {
        if (length is < 1 or > MaxBytes) throw new InvalidDataException("Image exceeds the 10 MB limit.");
        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length != length || buffer.Length > MaxBytes) throw new InvalidDataException("Invalid image size.");
        buffer.Position = 0;
        var info = await Image.IdentifyAsync(buffer, cancellationToken);
        if (info is null || info.Metadata.DecodedImageFormat is not (JpegFormat or PngFormat or WebpFormat) ||
            info.Width < 32 || info.Height < 32 || (long)info.Width * info.Height > MaxPixels)
            throw new InvalidDataException("Use a JPEG, PNG or WebP image between 32 pixels and 24 megapixels.");
        buffer.Position = 0;
        using var image = await Image.LoadAsync(buffer, cancellationToken);
        image.Mutate(x => x.AutoOrient());
        var width = image.Width;
        var height = image.Height;
        image.Metadata.ExifProfile = null;
        image.Metadata.IccProfile = null;
        image.Metadata.XmpProfile = null;
        var variants = new Dictionary<string, byte[]>();
        foreach (var (name, max) in Sizes)
        {
            using var resized = image.Clone(x => x.Resize(new ResizeOptions { Size = new Size(max, max), Mode = ResizeMode.Max }));
            using var output = new MemoryStream();
            await resized.SaveAsWebpAsync(output, new WebpEncoder { Quality = 78 }, cancellationToken);
            variants[name] = output.ToArray();
        }
        return (width, height, variants);
    }
}
