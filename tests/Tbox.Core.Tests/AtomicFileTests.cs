using Xunit;

namespace Tbox.Core.Tests;

public sealed class AtomicFileTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public async Task FailedOrCancelledReplacementAlwaysKeepsTheOriginal(int written, bool cancel)
    {
        var folder = Directory.CreateTempSubdirectory("tbox-save-");
        try
        {
            var path = Path.Combine(folder.FullName, "picture.png");
            byte[] original = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(path, original);
            using var cancellation = new CancellationTokenSource();
            var error = await Record.ExceptionAsync(() => AtomicFile.WriteAsync(path, async (output, token) =>
            {
                await output.WriteAsync(new byte[written], token);
                if (cancel) cancellation.Cancel();
                else throw new IOException("Simulated write failure");
            }, cancellation.Token));
            if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(error);
            else Assert.IsType<IOException>(error);
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Single(folder.GetFiles());
            await AtomicFile.WriteAsync(path, (output, token) => output.WriteAsync(new byte[] { 9 }, token).AsTask(), default);
            Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(path));
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }
}
