namespace Jellyfin.Plugin.Magnetify.Models;

/// <summary>
/// Lifecycle of a magnet entry.
/// </summary>
public enum EntryStatus
{
    /// <summary>
    /// Added by the user, waiting for a worker to pick it up.
    /// </summary>
    Pending = 0,

    /// <summary>
    /// Metadata is being downloaded from the BitTorrent swarm.
    /// </summary>
    Resolving = 1,

    /// <summary>
    /// Metadata is available and the Jellyfin library items have been written.
    /// </summary>
    Ready = 2,

    /// <summary>
    /// Resolution failed. <see cref="MagnetEntry.Error"/> explains why.
    /// </summary>
    Error = 3,

    /// <summary>
    /// The torrent has no peers yet. Magnetify keeps trying in the background.
    /// </summary>
    AwaitingMetadata = 4
}
