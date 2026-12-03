using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Magnetify.Configuration;

/// <summary>
/// User-editable Magnetify settings. Entries (the magnet links themselves) live in
/// a separate JSON store so playback state is not rewritten into Jellyfin's XML config.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the root folder that contains the <c>Movies</c> and <c>Shows</c>
    /// subfolders. It must be readable by the Jellyfin process.
    /// </summary>
    public string LibraryRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an optional cache folder. Empty means
    /// <c>&lt;jellyfin-data&gt;/Magnetify/cache</c>.
    /// </summary>
    public string CacheDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the URL clients use to reach this Jellyfin server, for example
    /// <c>https://jellyfin.example.com</c>. Empty falls back to the local server URL.
    /// </summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the soft limit for cached torrent data, in gigabytes.
    /// </summary>
    public int CacheLimitGigabytes { get; set; } = 20;

    /// <summary>
    /// Gets or sets how long unused torrent data is kept before eviction, in hours.
    /// </summary>
    public int CacheMaxAgeHours { get; set; } = 72;

    /// <summary>
    /// Gets or sets how long an idle streaming session stays open, in minutes.
    /// </summary>
    public int StreamIdleTimeoutMinutes { get; set; } = 20;

    /// <summary>
    /// Gets or sets the global download limit in megabits per second. Zero means
    /// unlimited.
    /// </summary>
    public int MaxDownloadRateMbps { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of peer connections per torrent.
    /// </summary>
    public int MaxConnectionsPerTorrent { get; set; } = 60;

    /// <summary>
    /// Gets or sets a value indicating whether DHT peer discovery is enabled.
    /// </summary>
    public bool EnableDht { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the torrent engine should try to
    /// open a port with UPnP/NAT-PMP. Off by default: most reverse-proxied setups
    /// do not want it.
    /// </summary>
    public bool EnablePortForwarding { get; set; }

    /// <summary>
    /// Gets or sets the incoming BitTorrent port. Zero picks a random free port.
    /// </summary>
    public int ListenPort { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether torrents that finish downloading
    /// are kept (pinned) instead of being evicted by the cache manager.
    /// </summary>
    public bool KeepCompletedTorrents { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether external subtitles found inside a
    /// torrent should be fetched next to the generated <c>.strm</c> file.
    /// </summary>
    public bool FetchSidecarSubtitles { get; set; } = true;
}
