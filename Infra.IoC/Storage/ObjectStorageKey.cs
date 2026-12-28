namespace Ecosystem.Infra.IoC.Storage;

/// <summary>
/// Decides where an upload is stored. The bucket is public and shared with other systems, so only
/// images are accepted, and only inside the folders the webs use.
/// </summary>
public static class ObjectStorageKey
{
    private static readonly HashSet<string> Folders =
        ["admins", "affiliates", "branding", "products", "tickets"];

    // The type is taken from here and not from the browser, so a file is never served as a web page.
    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".avif"] = "image/avif",
        [".bmp"] = "image/bmp",
        [".gif"] = "image/gif",
        [".heic"] = "image/heic",
        [".heif"] = "image/heif",
        [".ico"] = "image/x-icon",
        [".jfif"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".jpg"] = "image/jpeg",
        [".png"] = "image/png",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".webp"] = "image/webp",
    };

    public static (string Key, string ContentType) Build(string? folder, string fileName, string originalFileName)
    {
        var path = (folder ?? string.Empty).Replace('\\', '/').Trim('/');
        var segments = path.Split('/');
        if (!Folders.Contains(segments[0]) || segments.Any(segment => segment is "" or "." or ".."))
            throw new ArgumentException("The upload folder is not allowed.");

        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(Path.GetExtension(name)))
            name += Path.GetExtension(originalFileName.Replace('\\', '/'));

        var extension = Path.GetExtension(name);
        // SVG can carry scripts: only the brand logo, which administrators upload, may use it.
        if (segments[0] == "branding" && extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
            return ($"{path}/{name}", "image/svg+xml");

        if (!ImageTypes.TryGetValue(extension, out var contentType))
            throw new ArgumentException("Only images can be uploaded.");

        return ($"{path}/{name}", contentType);
    }
}
