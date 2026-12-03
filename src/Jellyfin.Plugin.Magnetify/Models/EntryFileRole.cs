namespace Jellyfin.Plugin.Magnetify.Models;

/// <summary>
/// The role a file inside a torrent plays for Magnetify.
/// </summary>
public enum EntryFileRole
{
    /// <summary>
    /// A playable video file.
    /// </summary>
    Video = 0,

    /// <summary>
    /// A subtitle that can be exposed next to the generated <c>.strm</c> file.
    /// </summary>
    Subtitle = 1,

    /// <summary>
    /// Anything else (samples, artwork, release notes). Kept for diagnostics only.
    /// </summary>
    Extra = 2
}
