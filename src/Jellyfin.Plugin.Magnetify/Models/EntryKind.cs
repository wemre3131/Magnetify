namespace Jellyfin.Plugin.Magnetify.Models;

/// <summary>
/// How a magnet entry should be presented in Jellyfin.
/// </summary>
public enum EntryKind
{
    /// <summary>
    /// Let Magnetify decide from the torrent's file names.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// A single movie (or a movie split across several files).
    /// </summary>
    Movie = 1,

    /// <summary>
    /// An episodic release: a single episode, a season pack or an anime batch.
    /// </summary>
    Series = 2
}
