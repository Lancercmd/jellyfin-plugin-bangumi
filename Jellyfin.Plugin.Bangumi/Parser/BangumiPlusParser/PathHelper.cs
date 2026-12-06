using System.IO;

namespace Jellyfin.Plugin.Bangumi.Parser.BangumiPlusParser;

/// <summary>
/// Path utilities for determining series folders from episode paths.
/// </summary>
internal static class PathHelper
{
    /// <summary>
    /// Get the series root folder from an episode file path.
    /// Walks up from the file to find the folder that contains the series.
    /// </summary>
    public static string? GetSeriesFolder(string? path, bool pathIsFile)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var dir = pathIsFile ? Path.GetDirectoryName(path) : path;
        if (string.IsNullOrEmpty(dir)) return null;

        // Walk up to find the series folder (the one whose parent is the library root)
        var current = new DirectoryInfo(dir);
        while (current?.Parent is not null)
        {
            var parent = current.Parent;
            // Heuristic: if parent has no video files directly, current is the series folder
            // Or simply: go up one level from the season folder to get the series folder
            // For simplicity, use the directory name of the parent of the season folder
            if (parent.Parent is not null && parent.Parent.Parent is not null)
                return current.FullName;

            current = parent;
        }

        return dir;
    }
}
