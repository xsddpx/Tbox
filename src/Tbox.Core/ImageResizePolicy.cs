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
    Webp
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

    public static ImagePixelSize CalculateTargetSize(int sourceWidth, int sourceHeight, ImageResizeOptions options)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "图片尺寸必须大于 0。");

        var (targetW, targetH) = options.Mode switch
        {
            ImageResizeMode.Percentage => CalculatePercentageSize(sourceWidth, sourceHeight, options.Percentage),
            ImageResizeMode.Dimensions => CalculateDimensionSize(sourceWidth, sourceHeight, options.TargetWidth, options.TargetHeight, options.KeepAspectRatio),
            _ => (sourceWidth, sourceHeight)
        };

        if (options.OnlyShrink && targetW >= sourceWidth && targetH >= sourceHeight)
            return new ImagePixelSize(sourceWidth, sourceHeight);

        return new ImagePixelSize(
            Math.Clamp(targetW, MinDimension, MaxDimension),
            Math.Clamp(targetH, MinDimension, MaxDimension));
    }

    private static (int width, int height) CalculatePercentageSize(int sourceWidth, int sourceHeight, double percentage)
    {
        var scale = Math.Clamp(percentage, MinPercentage, MaxPercentage) / 100.0;
        return (
            Math.Max(MinDimension, (int)Math.Round(sourceWidth * scale)),
            Math.Max(MinDimension, (int)Math.Round(sourceHeight * scale)));
    }

    private static (int width, int height) CalculateDimensionSize(
        int sourceWidth, int sourceHeight, int? targetWidth, int? targetHeight, bool keepAspectRatio)
    {
        var w = targetWidth is > 0 ? Math.Clamp(targetWidth.Value, MinDimension, MaxDimension) : (int?)null;
        var h = targetHeight is > 0 ? Math.Clamp(targetHeight.Value, MinDimension, MaxDimension) : (int?)null;

        if (w is null && h is null) return (sourceWidth, sourceHeight);

        if (!keepAspectRatio)
        {
            return (w ?? sourceWidth, h ?? sourceHeight);
        }

        if (w is not null && h is not null)
        {
            var scale = Math.Min(w.Value / (double)sourceWidth, h.Value / (double)sourceHeight);
            return (
                Math.Max(MinDimension, (int)Math.Round(sourceWidth * scale)),
                Math.Max(MinDimension, (int)Math.Round(sourceHeight * scale)));
        }

        if (w is not null)
        {
            var scale = w.Value / (double)sourceWidth;
            return (w.Value, Math.Max(MinDimension, (int)Math.Round(sourceHeight * scale)));
        }

        var heightScale = h!.Value / (double)sourceHeight;
        return (Math.Max(MinDimension, (int)Math.Round(sourceWidth * heightScale)), h.Value);
    }

    public static ImageOutputFormat ResolveOutputFormat(string sourcePath, ImageOutputFormat requested)
    {
        if (requested != ImageOutputFormat.KeepOriginal) return requested;

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => ImageOutputFormat.Jpeg,
            ".webp" => ImageOutputFormat.Webp,
            _ => ImageOutputFormat.Png
        };
    }

    public static string GetExtension(ImageOutputFormat format, string? sourcePath = null) => format switch
    {
        ImageOutputFormat.Jpeg => sourcePath is not null &&
            Path.GetExtension(sourcePath).Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpeg" : ".jpg",
        ImageOutputFormat.Webp => ".webp",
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
