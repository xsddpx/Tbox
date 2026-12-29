namespace Tbox.Core;

public enum ImageResizeMode
{
    Percentage,
    Dimensions
}

public enum ImageOutputFormat
{
    KeepOriginal,
    Png,
    Jpeg,
    Webp,
    Bmp
}

public enum ImageOutputDestination
{
    Subfolder,
    CustomFolder,
    OverwriteOriginal
}

public sealed record ImageResizeOptions(
    ImageResizeMode Mode = ImageResizeMode.Percentage,
    double Percentage = 50,
    int? TargetWidth = null,
    int? TargetHeight = null,
    bool KeepAspectRatio = true,
    bool OnlyShrink = false,
    ImageOutputFormat OutputFormat = ImageOutputFormat.KeepOriginal,
    int Quality = 90,
    ImageOutputDestination Destination = ImageOutputDestination.Subfolder,
    string? CustomOutputDirectory = null);

public readonly record struct ImagePixelSize(int Width, int Height);

public static class ImageResizePolicy
{
    public const double MinPercentage = 1;
    public const double MaxPercentage = 1000;
    public const int MinDimension = 1;
    public const int MaxDimension = 16384;
    private const int MaxWebpDimension = 16383;
    public const int MinQuality = 10;
    public const int MaxQuality = 100;
    public const string DefaultSubfolderName = "resized";

    public static readonly IReadOnlyList<string> SupportedExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".bmp"
    ];

    public static bool IsSupportedImageFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    public static ImagePixelSize CalculateTargetSize(int sourceWidth, int sourceHeight, ImageResizeOptions options,
        string? sourcePath = null)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "图片尺寸必须大于 0。");

        var output = sourcePath is null ? options.OutputFormat : ResolveOutputFormat(sourcePath, options.OutputFormat);
        var maximum = output == ImageOutputFormat.Webp ? MaxWebpDimension : MaxDimension;
        int Limit(int source) => options.OnlyShrink ? Math.Min(source, maximum) : maximum;
        var width = options.TargetWidth is > 0 ? options.TargetWidth : null;
        var height = options.TargetHeight is > 0 ? options.TargetHeight : null;
        if (options.Mode == ImageResizeMode.Dimensions && !options.KeepAspectRatio)
            return new(Math.Min(width ?? sourceWidth, Limit(sourceWidth)), Math.Min(height ?? sourceHeight, Limit(sourceHeight)));

        // Apply both output limits to a single scale before rounding either side.
        var requested = options.Mode == ImageResizeMode.Percentage
            ? Math.Clamp(options.Percentage, MinPercentage, MaxPercentage) / 100.0
            : width is null && height is null ? 1d
            : Math.Min((width ?? maximum) / (double)sourceWidth, (height ?? maximum) / (double)sourceHeight);
        var scale = Math.Min(requested, Math.Min(Limit(sourceWidth) / (double)sourceWidth, Limit(sourceHeight) / (double)sourceHeight));
        return new(Math.Max(MinDimension, (int)Math.Round(sourceWidth * scale)),
            Math.Max(MinDimension, (int)Math.Round(sourceHeight * scale)));
    }

    public static ImageOutputFormat ResolveOutputFormat(string sourcePath, ImageOutputFormat requested)
    {
        if (requested != ImageOutputFormat.KeepOriginal) return requested;

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => ImageOutputFormat.Jpeg,
            ".webp" => ImageOutputFormat.Webp,
            ".bmp" => ImageOutputFormat.Bmp,
            _ => ImageOutputFormat.Png
        };
    }

    public static string GetExtension(ImageOutputFormat format, string? sourcePath = null) => format switch
    {
        ImageOutputFormat.Jpeg => sourcePath is not null &&
            Path.GetExtension(sourcePath).Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpeg" : ".jpg",
        ImageOutputFormat.Webp => ".webp",
        ImageOutputFormat.Bmp => ".bmp",
        ImageOutputFormat.Png => ".png",
        _ => ".png"
    };

    public static string ResolveOutputPath(
        string sourcePath,
        ImageResizeOptions options,
        Func<string, bool>? fileExists = null)
    {
        var resolvedFormat = ResolveOutputFormat(sourcePath, options.OutputFormat);
        var ext = GetExtension(resolvedFormat, sourcePath);
        var sourceDir = Path.GetDirectoryName(sourcePath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(sourcePath);

        if (options.Destination == ImageOutputDestination.OverwriteOriginal)
        {
            if (options.OutputFormat == ImageOutputFormat.KeepOriginal) return sourcePath;
            var converted = Path.Combine(sourceDir, stem + ext);
            if (string.Equals(converted, sourcePath, StringComparison.OrdinalIgnoreCase)) return sourcePath;
            var existsCheck = fileExists ?? File.Exists;
            if (!existsCheck(converted)) return converted;
            for (var i = 1; i < 10000; i++)
            {
                var numbered = Path.Combine(sourceDir, $"{stem}_{i}{ext}");
                if (!existsCheck(numbered)) return numbered;
            }
            return Path.Combine(sourceDir, $"{stem}_{Guid.NewGuid():N}{ext}");
        }

        var targetDir = options.Destination == ImageOutputDestination.CustomFolder &&
                        !string.IsNullOrWhiteSpace(options.CustomOutputDirectory)
            ? options.CustomOutputDirectory!
            : Path.Combine(sourceDir, DefaultSubfolderName);

        var candidate = Path.Combine(targetDir, stem + ext);
        var exists = fileExists ?? File.Exists;
        if (!exists(candidate)) return candidate;

        for (var i = 1; i < 10000; i++)
        {
            var numbered = Path.Combine(targetDir, $"{stem}_{i}{ext}");
            if (!exists(numbered)) return numbered;
        }

        return Path.Combine(targetDir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }
}
