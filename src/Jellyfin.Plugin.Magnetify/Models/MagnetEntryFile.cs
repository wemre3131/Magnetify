namespace Jellyfin.Plugin.Magnetify.Models;

/// <summary>
/// One file discovered inside a resolved torrent. The pair
/// (<see cref="Path"/>, <see cref="Length"/>) identifies the file when the torrent is
/// re-added to the engine after a restart or cache eviction.
/// </summary>
public sealed class MagnetEntryFile
{
    /// <summary>
    /// Gets or sets the zero-based index of the file inside the torrent.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// Gets or sets the path of the file relative to the torrent root.
    /// </summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the size of the file in bytes.
    /// </summary>
    public long Length { get; set; }

    /// <summary>
    /// Gets or sets the role of the file.
    /// </summary>
    public EntryFileRole Role { get; set; } = EntryFileRole.Extra;

    /// <summary>
    /// Gets or sets the season number for episodic files.
    /// </summary>
    public int? Season { get; set; }

    /// <summary>
    /// Gets or sets the episode number for episodic files.
    /// </summary>
    public int? Episode { get; set; }

    /// <summary>
    /// Gets or sets the last episode number for multi-episode files.
    /// </summary>
    public int? EndEpisode { get; set; }

    /// <summary>
    /// Gets or sets the cleaned episode or movie title.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the multi-part movie disc number, if the file belongs to one.
    /// </summary>
    public int? Part { get; set; }

    /// <summary>
    /// Gets or sets the ISO-639 language code detected for a subtitle file.
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// Gets or sets the relative path of the subtitle's companion video, if known.
    /// </summary>
    public string? SubtitleForPath { get; set; }

    /// <summary>
    /// Creates a deep copy of this file descriptor.
    /// </summary>
    /// <returns>A copy that can be safely attached to another entry instance.</returns>
    public MagnetEntryFile Clone()
        => (MagnetEntryFile)MemberwiseClone();
}
