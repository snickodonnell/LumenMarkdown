using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LumenMarkdown.Core;

namespace LumenMarkdown;

/// <param name="Width">Width in pixels before any downscaling.</param>
internal sealed record DocumentImage(ImageSource Source, int Width);

/// <summary>
/// Loads the local images a document shows. Web images are never fetched, because that would tell their server the
/// document was opened; those, and images on other network computers, stay links.
/// </summary>
internal sealed class DocumentImages(string documentPath)
{
    private const int MaxImages = 64;
    private const long MaxFileBytes = 50 * 1024 * 1024;
    private const long MaxPixels = 100_000_000;
    private const int MaxDecodedWidth = 1840; // Twice the reading column, so images stay sharp on high-DPI screens.
    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp" };
    private readonly Dictionary<string, (DateTime Stamp, DocumentImage? Image)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns null when the image should be shown as a link instead.</summary>
    public DocumentImage? Get(string target)
    {
        if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var end = target.IndexOfAny(['?', '#']);
            var path = Path.GetFullPath(Uri.UnescapeDataString(end < 0 ? target : target[..end]), Path.GetDirectoryName(documentPath)!);
            if (!Types.Contains(Path.GetExtension(path)) || MarkdownLinkPolicy.NeedsNetworkConsent(documentPath, path)) return null;

            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxFileBytes) return null;
            if (_cache.TryGetValue(path, out var cached) && cached.Stamp == file.LastWriteTimeUtc) return cached.Image;
            if (_cache.Count >= MaxImages) _cache.Clear();
            var image = Load(path);
            _cache[path] = (file.LastWriteTimeUtc, image);
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static DocumentImage? Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            // The header gives the size first, so a small file can't expand into an enormous bitmap.
            var header = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int width = header.PixelWidth, height = header.PixelHeight;
            if ((long)width * height > MaxPixels) return null;

            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > MaxDecodedWidth) bitmap.DecodePixelWidth = MaxDecodedWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return new DocumentImage(bitmap, width);
        }
        catch (Exception) { return null; } // Image codecs report damaged files with many unrelated exception types.
    }
}
