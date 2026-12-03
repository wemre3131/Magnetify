using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Magnetify.Models;

/// <summary>
/// A magnet link that Magnetify knows about, together with everything that was
/// discovered about it after the torrent metadata arrived.
/// </summary>
public sealed class MagnetEntry
{
    /// <summary>
    /// Gets or sets the stable entry identifier.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the original magnet URI.
    /// </summary>
    public string MagnetUri { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the BitTorrent v1 or v2 info hash in lower-case hexadecimal.
    /// </summary>
    public string InfoHash { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the secret used to build the anonymous stream URL.
    /// </summary>
    public string StreamToken { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets or sets the user-supplied title override.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Gets or sets the requested presentation kind.
    /// </summary>
    public EntryKind Kind { get; set; } = EntryKind.Auto;

    /// <summary>
    /// Gets or sets the user-supplied series name.
    /// </summary>
    public string? SeriesNameOverride { get; set; }

    /// <summary>
    /// Gets or sets the user-supplied season number (used for anime batches with
    /// absolute episode numbers).
    /// </summary>
    public int? SeasonOverride { get; set; }

    /// <summary>
    /// Gets or sets the resolved series name.
    /// </summary>
    public string? SeriesName { get; set; }

    /// <summary>
    /// Gets or sets the resolved movie title.
    /// </summary>
    public string? MovieTitle { get; set; }

    /// <summary>
    /// Gets or sets the resolved release year, if one could be detected.
    /// </summary>
    public int? Year { get; set; }

    /// <summary>
    /// Gets or sets the display name reported by the torrent metadata.
    /// </summary>
    public string? TorrentName { get; set; }

    /// <summary>
    /// Gets or sets the current lifecycle status.
    /// </summary>
    public EntryStatus Status { get; set; } = EntryStatus.Pending;

    /// <summary>
    /// Gets or sets the last error message.
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Gets or sets the number of failed resolution attempts.
    /// </summary>
    public int RetryCount { get; set; }

    /// <summary>
    /// Gets or sets the total logical size of the torrent in bytes.
    /// </summary>
    public long TotalSize { get; set; }

    /// <summary>
    /// Gets or sets the allocated size of the cached torrent data in bytes.
    /// </summary>
    public long CacheBytes { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this entry must never be evicted.
    /// </summary>
    public bool Pinned { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the whole torrent should be fetched.
    /// </summary>
    public bool DownloadAll { get; set; }

    /// <summary>
    /// Gets or sets the time the entry was created.
    /// </summary>
    public DateTimeOffset AddedUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets or sets the time the entry was last changed.
    /// </summary>
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets or sets the time the entry was last streamed. Used by the cache evictor.
    /// </summary>
    public DateTimeOffset? LastAccessedUtc { get; set; }

    /// <summary>
    /// Gets or sets the time the library was last written for this entry.
    /// </summary>
    public DateTimeOffset? LastSyncedUtc { get; set; }

    /// <summary>
    /// Gets or sets the discovered files, ordered by torrent index.
    /// </summary>
    public List<MagnetEntryFile> Files { get; set; } = [];

    /// <summary>
    /// Gets or sets the generated library files.
    /// </summary>
    public List<LibraryFile> LibraryFiles { get; set; } = [];

    /// <summary>
    /// Gets a value indicating whether the entry has playable video files.
    /// </summary>
    [JsonIgnore]
    public bool HasVideo => Files.Any(f => f.Role == EntryFileRole.Video);

    /// <summary>
    /// Creates a deep copy of this entry. Entries are treated as immutable once
    /// published by <c>MagnetStore</c>, so callers copy, modify and replace.
    /// </summary>
    /// <returns>A detached copy.</returns>
    public MagnetEntry Clone()
        => new()
        {
            Id = Id,
            MagnetUri = MagnetUri,
            InfoHash = InfoHash,
            StreamToken = StreamToken,
            DisplayName = DisplayName,
            Kind = Kind,
            SeriesNameOverride = SeriesNameOverride,
            SeasonOverride = SeasonOverride,
            SeriesName = SeriesName,
            MovieTitle = MovieTitle,
            Year = Year,
            TorrentName = TorrentName,
            Status = Status,
            Error = Error,
            RetryCount = RetryCount,
            TotalSize = TotalSize,
            CacheBytes = CacheBytes,
            Pinned = Pinned,
            DownloadAll = DownloadAll,
            AddedUtc = AddedUtc,
            UpdatedUtc = UpdatedUtc,
            LastAccessedUtc = LastAccessedUtc,
            LastSyncedUtc = LastSyncedUtc,
            Files = Files.Select(f => f.Clone()).ToList(),
            LibraryFiles = LibraryFiles.Select(f => f.Clone()).ToList()
        };
}
