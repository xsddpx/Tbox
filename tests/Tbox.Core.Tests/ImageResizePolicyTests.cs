using Tbox.Core;
using Xunit;

namespace Tbox.Core.Tests;

public sealed class ImageResizePolicyTests
{
    [Theory]
    [InlineData("photo.png", ImageOutputFormat.Webp, 16383)]
    [InlineData("photo.WEBP", ImageOutputFormat.KeepOriginal, 16383)]
    [InlineData("photo.webp", ImageOutputFormat.Png, 16384)]
    [InlineData("photo.png", ImageOutputFormat.KeepOriginal, 16384)]
    public void WebpLimitFollowsTheResolvedFormatAndPreservesAspectRatio(string file, ImageOutputFormat output, int limit)
    {
        var options = new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: 20000, OutputFormat: output);
        Assert.Equal(new ImagePixelSize(limit, 8192), ImageResizePolicy.CalculateTargetSize(8, 4, options, file));
        var tall = options with { TargetWidth = null, TargetHeight = 20000 };
        Assert.Equal(new ImagePixelSize(8192, limit), ImageResizePolicy.CalculateTargetSize(4, 8, tall, file));
        var scaled = options with { Mode = ImageResizeMode.Percentage, Percentage = 200 };
        Assert.Equal(new ImagePixelSize(limit, 8192), ImageResizePolicy.CalculateTargetSize(10000, 5000, scaled, file));
    }

    [Theory]
    [InlineData("photo.png", true)]
    [InlineData("photo.JPG", true)]
    [InlineData("photo.jpeg", true)]
    [InlineData("photo.webp", true)]
    [InlineData("photo.bmp", true)]
    [InlineData("video.mp4", false)]
    [InlineData("note.txt", false)]
    [InlineData("", false)]
    public void recognizesSupportedImageExtensions(string path, bool expected)
    {
        Assert.Equal(expected, ImageResizePolicy.IsSupportedImageFile(path));
    }

    [Fact]
    public void percentageModeScalesBothUpAndDown()
    {
        var down = ImageResizePolicy.CalculateTargetSize(1920, 1080, new ImageResizeOptions(ImageResizeMode.Percentage, Percentage: 50));
        Assert.Equal(new ImagePixelSize(960, 540), down);

        var up = ImageResizePolicy.CalculateTargetSize(800, 600, new ImageResizeOptions(ImageResizeMode.Percentage, Percentage: 200));
        Assert.Equal(new ImagePixelSize(1600, 1200), up);
    }

    [Fact]
    public void dimensionsModePreservesAspectRatioWhenOneOrBothProvided()
    {
        var widthOnly = ImageResizePolicy.CalculateTargetSize(2000, 1000,
            new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: 500, TargetHeight: null, KeepAspectRatio: true));
        Assert.Equal(new ImagePixelSize(500, 250), widthOnly);

        var heightOnly = ImageResizePolicy.CalculateTargetSize(1000, 2000,
            new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: null, TargetHeight: 500, KeepAspectRatio: true));
        Assert.Equal(new ImagePixelSize(250, 500), heightOnly);

        var bothFit = ImageResizePolicy.CalculateTargetSize(2000, 1000,
            new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: 800, TargetHeight: 800, KeepAspectRatio: true));
        Assert.Equal(new ImagePixelSize(800, 400), bothFit);
    }

    [Fact]
    public void dimensionsModeStretchesWhenKeepAspectRatioIsDisabled()
    {
        var stretched = ImageResizePolicy.CalculateTargetSize(1920, 1080,
            new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: 500, TargetHeight: 500, KeepAspectRatio: false));
        Assert.Equal(new ImagePixelSize(500, 500), stretched);
    }

    [Fact]
    public void onlyShrinkPreventsUpscaling()
    {
        var same = ImageResizePolicy.CalculateTargetSize(600, 800,
            new ImageResizeOptions(ImageResizeMode.Percentage, Percentage: 200, OnlyShrink: true));
        Assert.Equal(new ImagePixelSize(600, 800), same);

        var shrunk = ImageResizePolicy.CalculateTargetSize(600, 800,
            new ImageResizeOptions(ImageResizeMode.Percentage, Percentage: 50, OnlyShrink: true));
        Assert.Equal(new ImagePixelSize(300, 400), shrunk);
    }

    [Theory]
    [InlineData(500, 800, 500, 500)]
    [InlineData(1500, 250, 1000, 250)]
    [InlineData(1500, 800, 1000, 500)]
    public void StretchWithOnlyShrinkLimitsEachAxis(int width, int height, int expectedWidth, int expectedHeight)
    {
        var options = new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: width, TargetHeight: height,
            KeepAspectRatio: false, OnlyShrink: true);
        Assert.Equal(new ImagePixelSize(expectedWidth, expectedHeight), ImageResizePolicy.CalculateTargetSize(1000, 500, options));
    }

    [Fact]
    public void SizeLimitPreservesAspectRatioForPercentAndSingleSide()
    {
        Assert.Equal(new ImagePixelSize(16384, 8192),
            ImageResizePolicy.CalculateTargetSize(10000, 5000, new ImageResizeOptions(Percentage: 200)));
        Assert.Equal(new ImagePixelSize(8192, 16384), ImageResizePolicy.CalculateTargetSize(500, 1000,
            new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: 12000)));
        Assert.Equal(new ImagePixelSize(16384, 8192), ImageResizePolicy.CalculateTargetSize(1000, 500,
            new ImageResizeOptions(ImageResizeMode.Dimensions, TargetHeight: 12000)));
    }

    [Fact]
    public void OriginalBitmapKeepsBmpExtensionInsideSubfolder()
    {
        Assert.Equal(Path.Combine("resized", "test.bmp"),
            ImageResizePolicy.ResolveOutputPath("test.BMP", new ImageResizeOptions(), _ => false));
    }

    [Fact]
    public void resolveOutputPathCreatesSubfolderAndAvoidsCollisions()
    {
        var root = Path.Combine(Path.GetTempPath(), "tbox-image-resize-tests");
        var source = Path.Combine(root, "photos", "cat.jpg");
        var options = new ImageResizeOptions(Destination: ImageOutputDestination.Subfolder);
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(root, "photos", "resized", "cat.jpg")
        };

        var output = ImageResizePolicy.ResolveOutputPath(source, options, existing.Contains);
        Assert.Equal(Path.Combine(root, "photos", "resized", "cat_1.jpg"), output);
    }

    [Fact]
    public void resolveOutputPathSupportsCustomFolderAndOverwrite()
    {
        var root = Path.Combine(Path.GetTempPath(), "tbox-image-resize-tests");
        var source = Path.Combine(root, "photos", "pic.png");
        var outputDirectory = Path.Combine(root, "out");
        var custom = ImageResizePolicy.ResolveOutputPath(source,
            new ImageResizeOptions(OutputFormat: ImageOutputFormat.Webp, Destination: ImageOutputDestination.CustomFolder, CustomOutputDirectory: outputDirectory),
            _ => false);
        Assert.Equal(Path.Combine(outputDirectory, "pic.webp"), custom);

        var overwrite = ImageResizePolicy.ResolveOutputPath(source,
            new ImageResizeOptions(OutputFormat: ImageOutputFormat.KeepOriginal, Destination: ImageOutputDestination.OverwriteOriginal),
            _ => true);
        Assert.Equal(source, overwrite);
    }

    [Fact]
    public void overwriteOriginalWithFormatChangeAvoidsClobberingExistingFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "tbox-image-resize-tests");
        var source = Path.Combine(root, "photos", "pic.jpg");
        var existingPng = Path.Combine(root, "photos", "pic.png");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source, existingPng };

        var output = ImageResizePolicy.ResolveOutputPath(source,
            new ImageResizeOptions(OutputFormat: ImageOutputFormat.Png, Destination: ImageOutputDestination.OverwriteOriginal),
            existing.Contains);
        Assert.Equal(Path.Combine(root, "photos", "pic_1.png"), output);
    }
}
