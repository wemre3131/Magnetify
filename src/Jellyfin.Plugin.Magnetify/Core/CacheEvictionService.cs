using System.Globalization;
using Jellyfin.Plugin.Magnetify.Configuration;
using Jellyfin.Plugin.Magnetify.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Keeps the on-demand torrent cache inside its configured bounds. Streaming only
/// downloads the pieces that are actually played, but a large library still
/// accumulates data over time, so this service evicts the least recently used
/// entries and removes cache directories that no longer belong to an entry.
/// </summary>
public sealed class CacheEvictionService
{
    private const long BytesPerGigabyte = 1024L * 1024L * 1024L;

    private readonly MagnetStore _store;
    private readonly MagnetEngine _engine;
    private readonly StreamSessionRegistry _sessions;
    private readonly ILogger<CacheEvictionService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="CacheEvictionService"/> class.
    /// </summary>
    /// <param name="store">The magnet store.</param>
    /// <param name="engine">The torrent engine.</param>
    /// <param name="sessions">The stream session registry.</param>
    /// <param name="logger">The logger.</param>
    public CacheEvictionService(
        MagnetStore store,
        MagnetEngine engine,
        StreamSessionRegistry sessions,
        ILogger<CacheEvictionService> logger)
    {
        _store = store;
        _engine = engine;
        _sessions = sessions;
        _logger = logger;
    }

    private static PluginConfiguration Configuration
        => Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");

    /// <summary>
    /// Measures every entry, removes orphaned cache directories and evicts data
    /// until the cache is inside its size and age limits.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A summary of the sweep.</returns>
    public async Task<CacheEvictionResult> EvictAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var configuration = Configuration;
            var entries = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);

            // Entries are keyed by info hash, and the torrent data directory is
            // keyed by info hash too. Grouping keeps the accounting correct even
            // if a store was edited by hand and contains duplicate hashes.
            var groups = entries
                .GroupBy(entry => entry.InfoHash, StringComparer.OrdinalIgnoreCase)
                .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                .ToList();

            var measurements = new Dictionary<Guid, long>();
            long totalBytes = 0;

            foreach (var group in groups)
            {
                var bytes = _engine.GetCacheBytes(group.First());
                totalBytes += bytes;
                foreach (var entry in group)
                {
                    measurements[entry.Id] = bytes;
                }
            }

            await _store.UpdateCacheBytesAsync(measurements, cancellationToken).ConfigureAwait(false);

            var (orphanCount, orphanBytes) = DeleteOrphanedDirectories(entries);
            var limit = configuration.CacheLimitGigabytes > 0
                ? configuration.CacheLimitGigabytes * BytesPerGigabyte
                : 0;
            var maxAge = configuration.CacheMaxAgeHours > 0
                ? TimeSpan.FromHours(configuration.CacheMaxAgeHours)
                : TimeSpan.Zero;
            var cutoff = maxAge > TimeSpan.Zero
                ? DateTimeOffset.UtcNow - maxAge
                : DateTimeOffset.MinValue;

            var candidates = new List<EvictionCandidate>();
            var protectedEntries = 0;

            foreach (var group in groups)
            {
                var entry = group.First();
                var bytes = measurements[entry.Id];

                if (group.Count() > 1 || !IsEvictable(entry, bytes, configuration))
                {
                    protectedEntries += group.Count();
                    continue;
                }

                if (bytes > 0)
                {
                    candidates.Add(new EvictionCandidate(entry, bytes, GetLastUsed(entry)));
                }
            }

            candidates.Sort((left, right) => left.LastUsed.CompareTo(right.LastUsed));

            var evicted = new Dictionary<Guid, long>();
            long evictedBytes = 0;

            // Age-based eviction runs first: data nobody has touched for days is
            // cheaper to drop than data that was streamed an hour ago.
            if (maxAge > TimeSpan.Zero)
            {
                foreach (var candidate in candidates.Where(candidate => candidate.LastUsed < cutoff).ToList())
                {
                    if (await TryEvictAsync(candidate, cancellationToken).ConfigureAwait(false))
                    {
                        candidates.Remove(candidate);
                        evicted[candidate.Entry.Id] = 0;
                        evictedBytes += candidate.Bytes;
                        totalBytes -= candidate.Bytes;
                    }
                }
            }

            // Then evict the least recently used entries until the size limit is
            // satisfied. candidates is already ordered oldest-first.
            if (limit > 0)
            {
                foreach (var candidate in candidates)
                {
                    if (totalBytes <= limit)
                    {
                        break;
                    }

                    if (await TryEvictAsync(candidate, cancellationToken).ConfigureAwait(false))
                    {
                        evicted[candidate.Entry.Id] = 0;
                        evictedBytes += candidate.Bytes;
                        totalBytes -= candidate.Bytes;
                    }
                }
            }

            if (evicted.Count > 0)
            {
                await _store.UpdateCacheBytesAsync(evicted, cancellationToken).ConfigureAwait(false);
            }

            if (totalBytes < 0)
            {
                totalBytes = 0;
            }

            if (evicted.Count > 0 || orphanCount > 0)
            {
                _logger.LogInformation(
                    "Magnetify cache sweep removed {Entries} entr(ies) and {Orphans} orphaned director(ies), freeing {Bytes}.",
                    evicted.Count,
                    orphanCount,
                    FormatBytes(evictedBytes + orphanBytes));
            }
            else
            {
                _logger.LogDebug(
                    "Magnetify cache sweep kept {Bytes} across {Entries} entr(ies).",
                    FormatBytes(totalBytes),
                    entries.Count);
            }

            return new CacheEvictionResult(
                totalBytes,
                evictedBytes,
                evicted.Count,
                protectedEntries,
                orphanCount,
                orphanBytes);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsEvictable(MagnetEntry entry, long cacheBytes, PluginConfiguration configuration)
    {
        if (cacheBytes <= 0 || entry.Pinned || entry.DownloadAll)
        {
            return false;
        }

        // Never delete data while a playback session is reading it. The same test
        // runs again in TryEvictAsync to narrow the race with a new stream.
        if (_sessions.HasOpenStream(entry.Id))
        {
            return false;
        }

        if (configuration.KeepCompletedTorrents && entry.TotalSize > 0 && cacheBytes >= entry.TotalSize)
        {
            return false;
        }

        return entry.Status is not EntryStatus.Resolving;
    }

    private static DateTimeOffset GetLastUsed(MagnetEntry entry)
        => entry.LastAccessedUtc ?? entry.LastSyncedUtc ?? entry.AddedUtc;

    private static string FormatBytes(long bytes)
        => bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes";

    private async Task<bool> TryEvictAsync(EvictionCandidate candidate, CancellationToken cancellationToken)
    {
        var entry = candidate.Entry;

        if (_sessions.HasOpenStream(entry.Id))
        {
            return false;
        }

        try
        {
            await _engine.RemoveEntryAsync(entry, deleteData: true, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Magnetify evicted {Bytes} from {Title}.",
                FormatBytes(candidate.Bytes),
                entry.DisplayName ?? entry.MovieTitle ?? entry.SeriesName ?? entry.TorrentName ?? entry.InfoHash);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Magnetify could not evict entry {EntryId}.", entry.Id);
            return false;
        }
    }

    private (int Count, long Bytes) DeleteOrphanedDirectories(IReadOnlyList<MagnetEntry> entries)
    {
        var root = Path.Combine(_engine.CacheRoot, "torrents");
        if (!Directory.Exists(root))
        {
            return (0, 0);
        }

        var known = entries
            .Select(entry => entry.InfoHash)
            .Where(infoHash => !string.IsNullOrWhiteSpace(infoHash))
            .Select(infoHash => infoHash.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var count = 0;
        long bytes = 0;

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(directory);
            if (known.Contains(name))
            {
                continue;
            }

            bytes += DiskUsage.GetPathBytes(directory);
            try
            {
                Directory.Delete(directory, recursive: true);
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Magnetify could not delete orphaned cache directory {Directory}.", directory);
            }
        }

        return (count, bytes);
    }

    private sealed record EvictionCandidate(MagnetEntry Entry, long Bytes, DateTimeOffset LastUsed);
}

/// <summary>
/// The outcome of a cache sweep.
/// </summary>
/// <param name="TotalBytes">The allocated cache size after the sweep.</param>
/// <param name="EvictedBytes">The number of bytes freed from tracked entries.</param>
/// <param name="EvictedEntries">The number of entries that were evicted.</param>
/// <param name="ProtectedEntries">The number of entries that were kept by policy.</param>
/// <param name="OrphanedDirectories">The number of untracked cache directories that were removed.</param>
/// <param name="OrphanedBytes">The number of bytes freed from untracked directories.</param>
public sealed record CacheEvictionResult(
    long TotalBytes,
    long EvictedBytes,
    int EvictedEntries,
    int ProtectedEntries,
    int OrphanedDirectories,
    long OrphanedBytes);
