using Jellyfin.Plugin.Magnetify.Models;

namespace Jellyfin.Plugin.Magnetify.Api;

/// <summary>
/// Request body for adding a magnet link.
/// </summary>
public sealed class AddMagnetRequest
{
    /// <summary>
    /// Gets or sets the magnet URI.
    /// </summary>
    public string? MagnetUri { get; set; }

    /// <summary>
    /// Gets or sets an optional title override.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Gets or sets the requested presentation.
    /// </summary>
    public EntryKind Kind { get; set; } = EntryKind.Auto;

    /// <summary>
    /// Gets or sets an optional series name override.
    /// </summary>
    public string? SeriesName { get; set; }

    /// <summary>
    /// Gets or sets an optional season override.
    /// </summary>
    public int? Season { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the entry must never be evicted.
    /// </summary>
    public bool Pinned { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the whole torrent should be downloaded.
    /// </summary>
    public bool DownloadAll { get; set; }
}

/// <summary>
/// Request body for changing an existing entry. A null property means "leave the
/// current value alone"; an empty string clears an optional override and a season
/// of zero clears the season override.
/// </summary>
public sealed class UpdateMagnetRequest
{
    /// <summary>
    /// Gets or sets the title override.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Gets or sets the requested presentation.
    /// </summary>
    public EntryKind? Kind { get; set; }

    /// <summary>
    /// Gets or sets the series name override.
    /// </summary>
    public string? SeriesName { get; set; }

    /// <summary>
    /// Gets or sets the season override. Zero clears it.
    /// </summary>
    public int? Season { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the entry must never be evicted.
    /// </summary>
    public bool? Pinned { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the whole torrent should be downloaded.
    /// </summary>
    public bool? DownloadAll { get; set; }
}

/// <summary>
/// The result of an add operation.
/// </summary>
/// <param name="Entry">The stored entry.</param>
/// <param name="Duplicate">Whether the info hash was already in the store.</param>
public sealed record AddMagnetResultDto(MagnetEntryDto Entry, bool Duplicate);

/// <summary>
/// A magnet entry as returned by the API.
/// </summary>
public sealed class MagnetEntryDto
{
    /// <summary>
    /// Gets or sets the stable entry identifier.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the original magnet URI.
    /// </summary>
    public string MagnetUri { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the info hash.
    /// </summary>
    public string InfoHash { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the title override.
    /// </summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Gets or sets the resolved presentation.
    /// </summary>
    public EntryKind Kind { get; set; }

    /// <summary>
    /// Gets or sets the series name override.
    /// </summary>
    public string? SeriesNameOverride { get; set; }

    /// <summary>
    /// Gets or sets the season override.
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
    /// Gets or sets the resolved release year.
    /// </summary>
    public int? Year { get; set; }

    /// <summary>
    /// Gets or sets the name reported by the torrent metadata.
    /// </summary>
    public string? TorrentName { get; set; }

    /// <summary>
    /// Gets or sets the lifecycle status.
    /// </summary>
    public EntryStatus Status { get; set; }

    /// <summary>
    /// Gets or sets the last error.
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Gets or sets the number of failed resolution attempts.
    /// </summary>
    public int RetryCount { get; set; }

    /// <summary>
    /// Gets or sets the logical torrent size in bytes.
    /// </summary>
    public long TotalSize { get; set; }

    /// <summary>
    /// Gets or sets the allocated cache size in bytes.
    /// </summary>
    public long CacheBytes { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the entry is protected from eviction.
    /// </summary>
    public bool Pinned { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the whole torrent is being downloaded.
    /// </summary>
    public bool DownloadAll { get; set; }

    /// <summary>
    /// Gets or sets the creation time.
    /// </summary>
    public DateTimeOffset AddedUtc { get; set; }

    /// <summary>
    /// Gets or sets the last change time.
    /// </summary>
    public DateTimeOffset UpdatedUtc { get; set; }

    /// <summary>
    /// Gets or sets the last stream time.
    /// </summary>
    public DateTimeOffset? LastAccessedUtc { get; set; }

    /// <summary>
    /// Gets or sets the last library write time.
    /// </summary>
    public DateTimeOffset? LastSyncedUtc { get; set; }

    /// <summary>
    /// Gets or sets the classified files. Null when the list endpoint was used.
    /// </summary>
    public IReadOnlyList<MagnetEntryFileDto>? Files { get; set; }

    /// <summary>
    /// Gets or sets the generated library files. Null when the list endpoint was used.
    /// </summary>
    public IReadOnlyList<LibraryFileDto>? LibraryFiles { get; set; }
}

/// <summary>
/// One classified torrent file.
/// </summary>
public sealed class MagnetEntryFileDto
{
    /// <summary>
    /// Gets or sets the torrent file index.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// Gets or sets the relative path.
    /// </summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the length in bytes.
    /// </summary>
    public long Length { get; set; }

    /// <summary>
    /// Gets or sets the role.
    /// </summary>
    public EntryFileRole Role { get; set; }

    /// <summary>
    /// Gets or sets the season number.
    /// </summary>
    public int? Season { get; set; }

    /// <summary>
    /// Gets or sets the episode number.
    /// </summary>
    public int? Episode { get; set; }

    /// <summary>
    /// Gets or sets the final episode number for multi-episode files.
    /// </summary>
    public int? EndEpisode { get; set; }

    /// <summary>
    /// Gets or sets the cleaned title.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the movie disc number.
    /// </summary>
    public int? Part { get; set; }

    /// <summary>
    /// Gets or sets the subtitle language.
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// Gets or sets the companion video path for a subtitle.
    /// </summary>
    public string? SubtitleForPath { get; set; }
}

/// <summary>
/// One generated <c>.strm</c> file.
/// </summary>
public sealed class LibraryFileDto
{
    /// <summary>
    /// Gets or sets the torrent file index.
    /// </summary>
    public int FileIndex { get; set; }

    /// <summary>
    /// Gets or sets the absolute <c>.strm</c> path.
    /// </summary>
    public string StrmPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the absolute <c>.nfo</c> path.
    /// </summary>
    public string? NfoPath { get; set; }

    /// <summary>
    /// Gets or sets the copied subtitle sidecar paths.
    /// </summary>
    public IReadOnlyList<string> SidecarPaths { get; set; } = [];
}

/// <summary>
/// A snapshot of the plugin and its BitTorrent engine.
/// </summary>
public sealed class MagnetifyStatusDto
{
    /// <summary>
    /// Gets or sets the private plugin storage directory.
    /// </summary>
    public string StoragePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the torrent cache root.
    /// </summary>
    public string CacheRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the library root.
    /// </summary>
    public string LibraryRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the number of stored entries.
    /// </summary>
    public int EntryCount { get; set; }

    /// <summary>
    /// Gets or sets the allocated cache size in bytes.
    /// </summary>
    public long CacheBytes { get; set; }

    /// <summary>
    /// Gets or sets the configured cache limit in bytes. Zero means unlimited.
    /// </summary>
    public long CacheLimitBytes { get; set; }

    /// <summary>
    /// Gets or sets the engine snapshot.
    /// </summary>
    public MagnetifyEngineDto Engine { get; set; } = new();

    /// <summary>
    /// Gets or sets the currently open streams.
    /// </summary>
    public IReadOnlyList<StreamSessionDto> Streams { get; set; } = [];
}

/// <summary>
/// A BitTorrent engine snapshot.
/// </summary>
public sealed class MagnetifyEngineDto
{
    /// <summary>
    /// Gets or sets a value indicating whether the engine has been created.
    /// </summary>
    public bool Running { get; set; }

    /// <summary>
    /// Gets or sets the number of registered torrents.
    /// </summary>
    public int Torrents { get; set; }

    /// <summary>
    /// Gets or sets the number of entries with an open stream.
    /// </summary>
    public int OpenStreamEntries { get; set; }

    /// <summary>
    /// Gets or sets the number of connected stream readers.
    /// </summary>
    public int StreamReaders { get; set; }

    /// <summary>
    /// Gets or sets the current download rate in bytes per second.
    /// </summary>
    public long DownloadRate { get; set; }

    /// <summary>
    /// Gets or sets the current upload rate in bytes per second.
    /// </summary>
    public long UploadRate { get; set; }
}

/// <summary>
/// One open stream.
/// </summary>
public sealed class StreamSessionDto
{
    /// <summary>
    /// Gets or sets the entry identifier.
    /// </summary>
    public Guid EntryId { get; set; }

    /// <summary>
    /// Gets or sets the torrent file index.
    /// </summary>
    public int FileIndex { get; set; }

    /// <summary>
    /// Gets or sets the number of connected readers.
    /// </summary>
    public int Readers { get; set; }

    /// <summary>
    /// Gets or sets the last read time.
    /// </summary>
    public DateTimeOffset LastAccessUtc { get; set; }

    /// <summary>
    /// Gets or sets the stream length in bytes.
    /// </summary>
    public long Length { get; set; }
}
