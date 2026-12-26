using System.Diagnostics;

namespace Mimuk.Web.Modules.Media;

public sealed class MediaProcessor
{
    public const long MaxBytes = 10 * 1024 * 1024;
    public const int MaxPixels = 24_000_000;
    private static readonly Dictionary<string, int> Sizes = new() { ["thumb"] = 160, ["card"] = 480, ["detail"] = 1200, ["large"] = 1920 };
    public async Task<(int Width, int Height, Dictionary<string, byte[]> Variants)> ProcessAsync(Stream input, long length, CancellationToken cancellationToken)
    {
        if (length is < 1 or > MaxBytes) throw new InvalidDataException("Image exceeds the 10 MB limit.");
        var root = Path.Combine(Path.GetTempPath(), "mimuk-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "input");
            await using (var file = File.Create(source)) await input.CopyToAsync(file, cancellationToken);
            if (new FileInfo(source).Length != length) throw new InvalidDataException("Invalid image size.");
            var probe = await RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,codec_name", "-of", "csv=p=0", source], cancellationToken);
            var parts = probe.Trim().Split(',');
            if (parts.Length < 3 || !int.TryParse(parts[1], out var width) || !int.TryParse(parts[2], out var height) ||
                parts[0] is not ("mjpeg" or "png" or "webp") || width < 32 || height < 32 || (long)width * height > MaxPixels)
                throw new InvalidDataException("Use a JPEG, PNG or WebP image between 32 pixels and 24 megapixels.");
            var variants = new Dictionary<string, byte[]>();
            foreach (var (name, max) in Sizes)
            {
                var target = Path.Combine(root, name + ".webp");
                await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-threads", "1", "-i", source, "-frames:v", "1", "-vf", $"scale='min({max},iw)':'min({max},ih)':force_original_aspect_ratio=decrease", "-map_metadata", "-1", "-c:v", "libwebp", "-quality", "78", target], cancellationToken);
                variants[name] = await File.ReadAllBytesAsync(target, cancellationToken);
            }
            return (width, height, variants);
        }
        finally { Directory.Delete(root, true); }
    }
    private static async Task<string> RunAsync(string command, string[] arguments, CancellationToken ct)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true } };
        foreach (var arg in arguments) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); throw new InvalidDataException("Image processing timed out."); }
        var error = await process.StandardError.ReadToEndAsync(ct);
        if (process.ExitCode != 0) throw new InvalidDataException("Image could not be decoded or processed. " + error[..Math.Min(error.Length, 200)]);
        return await process.StandardOutput.ReadToEndAsync(ct);
    }
}
