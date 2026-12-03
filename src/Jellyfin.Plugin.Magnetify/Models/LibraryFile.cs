namespace Jellyfin.Plugin.Magnetify.Models;

/// <summary>
/// A generated <c>.strm</c> file (and its optional sidecars) that belongs to an entry.
/// </summary>
public sealed class LibraryFile
{
    /// <summary>
    /// Gets or sets the torrent file index this shortcut points at.
    /// </summary>
    public int FileIndex { get; set; }

    /// <summary>
    /// Gets or sets the absolute path to the generated <c>.strm</c> file.
    /// </summary>
    public string StrmPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the absolute path to the generated <c>.nfo</c> file, if any.
    /// </summary>
    public string? NfoPath { get; set; }

    /// <summary>
    /// Gets or sets the absolute paths of subtitle sidecars copied next to the
    /// <c>.strm</c> file.
    /// </summary>
    public List<string> SidecarPaths { get; set; } = [];

    /// <summary>
    /// Creates a deep copy of this descriptor.
    /// </summary>
    /// <returns>A copy that can be safely attached to another entry instance.</returns>
    public LibraryFile Clone()
        => new()
        {
            FileIndex = FileIndex,
            StrmPath = StrmPath,
            NfoPath = NfoPath,
            SidecarPaths = [.. SidecarPaths]
        };
}
