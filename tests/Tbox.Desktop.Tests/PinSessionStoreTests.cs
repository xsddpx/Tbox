using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class PinSessionStoreTests
{
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void SessionsThatCannotBeRestoredNeverReplaceTheLastReadableSession()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-pin-limit-");
        try
        {
            var store = new PinSessionStore(folder.FullName);
            var state = new SavedPin(new DesktopPlacement(20, 20, 8, 4), 1, 1, new PixelRegion(0, 0, 8, 4),
                new AnnotationSnapshotData([], [], [], []), true, null);
            var pin = new PinSessionImage(state, CaptureFrameHistoryTests.TestPng(8, 4));
            foreach (var count in new[] { 199, 200 })
            {
                store.Save("before", true, Enumerable.Repeat(pin, count).ToArray());
                Assert.Equal(count, store.ReadForUpgrade("after").Pins.Count);
            }
            var error = Assert.Throws<InvalidDataException>(() =>
                store.Save("before", false, Enumerable.Repeat(pin, 201).ToArray()));
            Assert.Contains("201", error.Message);
            Assert.Contains("200", error.Message);
            Assert.Throws<InvalidDataException>(() => store.Save("before", false, [pin with { Png = [] }]));
            var unchanged = store.ReadForUpgrade("after");
            Assert.True(unchanged.Hidden);
            Assert.Equal(200, unchanged.Pins.Count);
            Assert.Equal(pin.Png, unchanged.Pins[^1].Png);
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void SingleImageLimitIsInclusiveForSavingAndRestoring()
    {
        const long maximum = 128L * 1024 * 1024;
        PinSessionStore.ValidateImageSize(maximum);
        Assert.Throws<InvalidDataException>(() => PinSessionStore.ValidateImageSize(0));
        var error = Assert.Throws<InvalidDataException>(() => PinSessionStore.ValidateImageSize(maximum + 1));
        Assert.Contains("128 MiB", error.Message);
    }
}
