using Xunit;

namespace Tbox.Core.Tests;

public sealed class ShelfSessionTests
{
    [Theory]
    [InlineData("photo.JpEg", ShelfKind.Image, true, false, true)]
    [InlineData("wall.bmp", ShelfKind.Image, true, false, true)]
    [InlineData("photo.webp", ShelfKind.Image, true, false, true)]
    [InlineData("loop.GIF", ShelfKind.Animation, false, true, true)]
    [InlineData("clip.webm", ShelfKind.Video, false, true, false)]
    [InlineData("clip.MP4", ShelfKind.Video, false, true, false)]
    public void RecognizesMediaAndOffersOnlyCompatibleActions(string name, ShelfKind kind, bool resize, bool convert, bool pin)
    {
        var item = new ShelfSession().AddFile(name)!;
        Assert.Equal(kind, item.Kind);
        Assert.Equal((resize, convert, pin), (item.CanResize, item.CanConvert, item.CanPin));
    }

    [Fact]
    public void RejectsUnsupportedAndBlankItemsAndHandlesNavigationOnEmptyShelf()
    {
        var session = new ShelfSession();
        Assert.Null(session.AddText("  \r\n "));
        Assert.Null(session.AddFile("not-an-image.png.txt"));
        session.Step(-1);
        Assert.Null(session.Current);
        Assert.False(session.UndoRemove());
    }

    [Fact]
    public void ImportsKeepTheirOrderAndRepeatedPathsSelectTheSameCard()
    {
        var session = new ShelfSession();
        var first = session.AddFile("one.png", select: false);
        var middle = session.AddFile("two.jpg", select: false);
        var last = session.AddFile("three.webp", animated: true, select: false);
        Assert.Same(first, session.Current);
        session.Step(-1);
        Assert.Same(last, session.Current);
        Assert.Equal(ShelfKind.Animation, last!.Kind);
        session.Step(1);
        Assert.Same(first, session.Current);
        Assert.Same(middle, session.AddFile(Path.Combine(".", "two.jpg")));
        Assert.Equal(1, session.Index);
        Assert.Equal(3, session.Items.Count);
    }

    [Fact]
    public void ReturningAResultKeepsItsSourceAndGroupsThemEvenIfSelectionChanged()
    {
        var session = new ShelfSession();
        var source = session.AddFile("photo.png")!;
        var other = session.AddFile("new.mp4")!;
        var result = session.AddFile("annotated.png", parent: source.Id, temporary: true)!;
        var text = session.AddText("Testing", parent: result.Id)!;
        Assert.Equal([other, source, result, text], session.Items);
        Assert.Same(result, session.Get(text.Parent));
        Assert.Same(source, session.Get(result.Parent));
        Assert.True(session.HasUnsavedItems);
        session.MarkSaved(result.Id, "output.png");
        Assert.Equal("output.png", session.Get(result.Id)!.Name);
        Assert.False(session.Get(result.Id)!.Temporary);
        Assert.Same(text, session.Current);
        Assert.Equal("photo.png", source.Name);
    }

    [Fact]
    public void UndoRestoresMultipleCardsInPlaceWithoutDeletingOriginalFiles()
    {
        using var file = new TempFile();
        var session = new ShelfSession();
        var one = session.AddFile(file.Path)!;
        var two = session.AddText("two")!;
        var three = session.AddFile("three.mov")!;
        session.Select(one.Id);
        session.Remove([three.Id, one.Id]);
        Assert.True(File.Exists(file.Path));
        Assert.Same(two, session.Current);
        Assert.True(session.UndoRemove());
        Assert.Equal([three, two, one], session.Items);
        Assert.Same(one, session.Current);
        Assert.False(session.UndoRemove());
        session.Remove([one.Id]);
        var imported = session.AddFile(file.Path);
        session.UndoRemove();
        Assert.Same(imported, session.Find(file.Path));
        Assert.Equal(3, session.Items.Count);
    }

    [Fact]
    public void RemovingEarlierCardsWithTheSelectionPicksTheNextSurvivingCard()
    {
        var session = new ShelfSession();
        var items = Enumerable.Range(0, 6).Select(i => session.AddFile($"{i}.png", select: false)!).ToArray();
        session.Select(items[2].Id);
        session.Remove([items[0].Id, items[2].Id, items[3].Id]);
        Assert.Same(items[4], session.Current);
        Assert.True(session.UndoRemove());
        Assert.Same(items[2], session.Current);
    }

    [Fact]
    public void CapacityBlocksOnlyNewCardsAndDoesNotPartiallyRestoreABatch()
    {
        var session = new ShelfSession();
        var first = session.AddFile("one.png")!;
        var second = session.AddFile("two.png")!;
        while (session.Available > 0) Assert.NotNull(session.AddText("text"));
        Assert.Null(session.AddFile("full.png"));
        Assert.Same(first, session.AddFile("one.png"));
        session.Remove([first.Id, second.Id]);
        var extra = session.AddText("extra")!;
        Assert.False(session.UndoRemove());
        Assert.Same(extra, session.Current);
        Assert.Null(session.Get(first.Id));
        Assert.Null(session.Get(second.Id));
        Assert.True(session.CanUndo);
    }

    [Fact]
    public void ChangingTheScreenshotFolderCannotRestoreStaleCapturesFromUndo()
    {
        var session = new ShelfSession();
        var a = session.AddFile("first/a.png", capture: true)!;
        var b = session.AddFile("second/b.png", capture: true)!;
        var c = session.AddFile("first/manual.png")!;
        session.Remove([a.Id, c.Id]);
        session.ForgetCaptures(Path.GetFullPath("second"));
        Assert.True(session.UndoRemove());
        Assert.Equal([c, b], session.Items);
        session.ForgetCaptures();
        Assert.Equal([c], session.Items);
    }

    private sealed class TempFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".png");
        public TempFile() => File.WriteAllText(Path, "kept");
        public void Dispose() => File.Delete(Path);
    }
}
