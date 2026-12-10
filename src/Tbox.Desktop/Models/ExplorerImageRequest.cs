using Tbox.Core;

namespace Tbox.Desktop;

internal sealed record ExplorerImageRequest(bool Pin, string[] Paths)
{
    internal static bool TryParse(string[] args, out ExplorerImageRequest? request)
    {
        request = null;
        if (args.Length < 2 || args[0] is not ("--explorer-pin" or "--explorer-resize")) return false;
        var paths = args.Skip(1).ToArray();
        if (paths.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !ImageResizePolicy.IsSupportedImageFile(path))) return false;
        request = new ExplorerImageRequest(args[0] == "--explorer-pin", paths);
        return true;
    }

    internal static bool MatchesSelection(IReadOnlyList<string> paths, int selectedCount) =>
        selectedCount > 0 && paths.Count == selectedCount && paths.All(ImageResizePolicy.IsSupportedImageFile);
}
