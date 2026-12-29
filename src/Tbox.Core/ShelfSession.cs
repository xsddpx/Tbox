namespace Tbox.Core;

public enum ShelfKind { Image, Animation, Video, Text }

// The shelf only holds references to local files. Text is never written to the settings store.
public sealed record ShelfItem(Guid Id, ShelfKind Kind, string Name, string? FilePath = null,
    string? Text = null, Guid? Parent = null, bool Capture = false, bool Temporary = false)
{
    public bool IsVisual => Kind != ShelfKind.Text;
    public bool CanConvert => Kind is ShelfKind.Video or ShelfKind.Animation;
    public bool CanResize => FilePath is not null && ImageResizePolicy.IsSupportedImageFile(FilePath);
    public bool CanPin => Kind != ShelfKind.Video;
    public static ShelfKind? Classify(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".mp4" or ".mov" or ".m4v" or ".webm" or ".mkv" or ".avi" => ShelfKind.Video,
        ".gif" => ShelfKind.Animation,
        _ when ImageResizePolicy.IsSupportedImageFile(file) => ShelfKind.Image,
        _ => null
    };
}

// Session ordering and undo are independent of UI controls. Removing a card never deletes the file.
public sealed class ShelfSession
{
    public const int Capacity = 200;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly List<ShelfItem> _items = [];
    private List<(ShelfItem Item, int Position)> _removed = [];
    private Guid? _previousSelection;
    public IReadOnlyList<ShelfItem> Items => _items;
    public ShelfItem? Current { get; private set; }
    public int Index => Current is null ? -1 : _items.IndexOf(Current);
    public bool CanUndo => _removed.Count != 0;
    public bool HasUnsavedItems => _items.Any(item => item.Temporary);
    public int Available => Capacity - _items.Count;

    public ShelfItem? Find(string file) => _items.FirstOrDefault(i => Paths.Equals(i.FilePath, file));
    public ShelfItem? Get(Guid? id) => id is null ? null : _items.FirstOrDefault(i => i.Id == id);
    public void Select(Guid id) => Current = Get(id) ?? Current;
    public void Step(int offset)
    {
        if (_items.Count != 0) Current = _items[((Index + offset) % _items.Count + _items.Count) % _items.Count];
    }

    public ShelfItem? AddFile(string file, bool capture = false, Guid? parent = null, bool temporary = false,
        string? name = null, bool animated = false, bool select = true)
    {
        if (ShelfItem.Classify(file) is not { } kind) return null;
        var path = Path.GetFullPath(file);
        if (Find(path) is { } prior)
        {
            if (select) Current = prior;
            return prior;
        }
        return Add(new(Guid.NewGuid(), animated ? ShelfKind.Animation : kind, name ?? Path.GetFileName(path),
            path, Parent: parent, Capture: capture, Temporary: temporary), select);
    }

    public ShelfItem? AddText(string value, string name = "文字片段", Guid? parent = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Add(new(Guid.NewGuid(), ShelfKind.Text, name, Text: value, Parent: parent, Temporary: true), true);
    }

    private ShelfItem? Add(ShelfItem item, bool select)
    {
        if (_items.Count >= Capacity) return null;
        var parent = Get(item.Parent);
        var position = parent is not null ? _items.IndexOf(parent) + 1 : select ? 0 : _items.Count;
        _items.Insert(position, item);
        if (select || Current is null) Current = item;
        return item;
    }

    public void MarkSaved(Guid id, string file)
    {
        if (Get(id) is not { Temporary: true } item) return;
        var path = Path.GetFullPath(file);
        if (Find(path) is { } existing && existing.Id != id)
        {
            _items.Remove(item);
            if (Current == item) Current = existing;
            return;
        }
        var saved = item with { FilePath = path, Name = Path.GetFileName(path), Temporary = false };
        _items[_items.IndexOf(item)] = saved;
        if (Current == item) Current = saved;
    }

    public void Remove(IEnumerable<Guid> ids)
    {
        var removing = ids.ToHashSet();
        var rows = _items.Select((item, i) => (Item: item, Position: i)).Where(r => removing.Contains(r.Item.Id)).ToList();
        if (rows.Count == 0) return;
        _removed = rows;
        _previousSelection = Current?.Id;
        // Preserve the nearest surviving neighbour when removing cards on both sides.
        var selected = Index;
        var index = selected - rows.Count(row => row.Position < selected);
        _items.RemoveAll(i => removing.Contains(i.Id));
        if (Current is not null && removing.Contains(Current.Id))
            Current = _items.Count == 0 ? null : _items[Math.Min(index, _items.Count - 1)];
    }

    public bool UndoRemove()
    {
        if (!CanUndo) return false;
        var eligible = _removed.Where(r => r.Item.FilePath is null || Find(r.Item.FilePath) is null).ToArray();
        if (eligible.Length > Available) return false;
        foreach (var (item, position) in eligible) _items.Insert(Math.Min(position, _items.Count), item);
        Current = Get(_previousSelection) ?? Current ?? _items.FirstOrDefault();
        _removed.Clear();
        return true;
    }

    public void ForgetCaptures(string? directory = null)
    {
        bool Obsolete(ShelfItem item) => item.Capture &&
            (directory is null || !Paths.Equals(Path.GetDirectoryName(item.FilePath), directory));
        _removed.RemoveAll(r => Obsolete(r.Item));
        _items.RemoveAll(item => Obsolete(item));
        if (Current is not null && Obsolete(Current)) Current = _items.FirstOrDefault();
    }
}
