using System.Collections.Concurrent;
using Jellyfin.Plugin.Magnetify.Models;
using Microsoft.Extensions.Logging;
using MonoTorrent;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Turns magnet links into classified library entries. Resolution runs in a single
/// background worker so a large import cannot saturate the BitTorrent swarm or the
/// Jellyfin library scanner.
/// </summary>
public sealed class EntrySyncService : IDisposable
{
    private const int MaxPermanentRetries = 10;

    private readonly MagnetStore _store;
    private readonly MagnetEngine _engine;
    private readonly LibraryWriter _libraryWriter;
    private readonly ILogger<EntrySyncService> _logger;
    private readonly ConcurrentQueue<Guid> _queue = new();
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _workerLock = new();
    private Task? _worker;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntrySyncService"/> class.
    /// </summary>
    /// <param name="store">The magnet store.</param>
    /// <param name="engine">The torrent engine.</param>
    /// <param name="libraryWriter">The library writer.</param>
    /// <param name="logger">The logger.</param>
    public EntrySyncService(
        MagnetStore store,
        MagnetEngine engine,
        LibraryWriter libraryWriter,
        ILogger<EntrySyncService> logger)
    {
        _store = store;
        _engine = engine;
        _libraryWriter = libraryWriter;
        _logger = logger;
    }

    /// <summary>
    /// Adds a magnet link. Info hashes are deduplicated, so re-adding the same
    /// torrent returns the existing entry.
    /// </summary>
    /// <param name="magnetUri">The magnet URI.</param>
    /// <param name="displayName">An optional title override.</param>
    /// <param name="kind">The requested presentation.</param>
    /// <param name="seriesName">An optional series name override.</param>
    /// <param name="season">An optional season override.</param>
    /// <param name="pinned">Whether the entry must never be evicted.</param>
    /// <param name="downloadAll">Whether the full torrent should be downloaded.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stored entry and whether it already existed.</returns>
    public async Task<(MagnetEntry Entry, bool Duplicate)> AddAsync(
        string magnetUri,
        string? displayName = null,
        EntryKind kind = EntryKind.Auto,
        string? seriesName = null,
        int? season = null,
        bool pinned = false,
        bool downloadAll = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(magnetUri))
        {
            throw new ArgumentException("A magnet link is required.", nameof(magnetUri));
        }

        var trimmed = magnetUri.Trim();
        if (!MagnetLink.TryParse(trimmed, out var magnet))
        {
            throw new ArgumentException("That is not a valid magnet link.", nameof(magnetUri));
        }

        var infoHash = magnet.InfoHashes.V1OrV2.ToHex().ToLowerInvariant();
        var existing = await _store.FindByInfoHashAsync(infoHash, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return (existing, true);
        }

        var entry = new MagnetEntry
        {
            MagnetUri = trimmed,
            InfoHash = infoHash,
            DisplayName = Clean(displayName),
            Kind = kind,
            SeriesNameOverride = Clean(seriesName),
            SeasonOverride = season,
            Pinned = pinned,
            DownloadAll = downloadAll,
            TorrentName = Clean(magnet.Name) ?? Clean(displayName),
            Status = EntryStatus.Pending
        };

        entry = await _store.AddAsync(entry, cancellationToken).ConfigureAwait(false);
        Enqueue(entry.Id);
        return (entry, false);
    }

    /// <summary>
    /// Queues an entry for a background refresh.
    /// </summary>
    /// <param name="entryId">The entry identifier.</param>
    public void Enqueue(Guid entryId)
    {
        if (_disposed)
        {
            return;
        }

        EnsureWorker();
        _queue.Enqueue(entryId);
        _signal.Release();
    }

    /// <summary>
    /// Re-resolves every entry. Used by the scheduled sync task and the first
    /// startup after configuration changes.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of entries that were processed.</returns>
    public async Task<int> SyncAllAsync(CancellationToken cancellationToken = default)
    {
        var entries = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var processed = 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.Status == EntryStatus.Resolving)
            {
                // A previous run (or a shutdown) may have left the entry marked as
                // resolving. Only skip it while the attempt is still fresh.
                if (entry.UpdatedUtc > DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10))
                {
                    continue;
                }

                entry.Status = EntryStatus.Pending;
                await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);
            }

            if (entry.Status == EntryStatus.Error && entry.RetryCount >= MaxPermanentRetries)
            {
                continue;
            }

            try
            {
                await SyncCoreAsync(entry.Id, cancellationToken).ConfigureAwait(false);
                processed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Magnetify could not sync entry {EntryId}.", entry.Id);
            }
        }

        return processed;
    }

    /// <summary>
    /// Queues every entry for a background refresh. The scheduled task and the
    /// dashboard's "Sync now" button both use this so a large library never blocks
    /// an HTTP request.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of entries that were queued.</returns>
    public async Task<int> EnqueueAllAsync(CancellationToken cancellationToken = default)
    {
        var entries = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var queued = 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Enqueue(entry.Id);
            queued++;
        }

        return queued;
    }

    /// <summary>
    /// Marks an entry for a full re-resolution.
    /// </summary>
    /// <param name="entryId">The entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><see langword="true"/> when the entry exists.</returns>
    public async Task<bool> RefreshAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        var entry = await _store.GetAsync(entryId, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return false;
        }

        entry.Status = EntryStatus.Pending;
        entry.Error = null;
        entry.RetryCount = 0;
        await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);
        Enqueue(entryId);
        return true;
    }

    /// <summary>
    /// Removes an entry together with its generated library files.
    /// </summary>
    /// <param name="entryId">The entry identifier.</param>
    /// <param name="deleteCache">Whether cached torrent data should be deleted.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><see langword="true"/> when the entry existed.</returns>
    public async Task<bool> RemoveAsync(Guid entryId, bool deleteCache, CancellationToken cancellationToken = default)
    {
        var entry = await _store.GetAsync(entryId, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return false;
        }

        await _libraryWriter.RemoveAsync(entry, cancellationToken).ConfigureAwait(false);

        var others = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var sharedInfoHash = others.Any(other =>
            other.Id != entry.Id
            && string.Equals(other.InfoHash, entry.InfoHash, StringComparison.OrdinalIgnoreCase));

        await _engine.RemoveEntryAsync(entry, deleteCache && !sharedInfoHash, cancellationToken).ConfigureAwait(false);
        await _store.RemoveAsync(entryId, cancellationToken).ConfigureAwait(false);
        _libraryWriter.QueueScan();
        return true;
    }

    private void EnsureWorker()
    {
        if (_worker is not null)
        {
            return;
        }

        lock (_workerLock)
        {
            _worker ??= Task.Run(WorkerLoopAsync);
        }
    }

    private async Task WorkerLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(_shutdown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!_queue.TryDequeue(out var entryId))
            {
                continue;
            }

            try
            {
                await SyncCoreAsync(entryId, _shutdown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Magnetify background sync failed for entry {EntryId}.", entryId);
            }
        }
    }

    private async Task SyncCoreAsync(Guid entryId, CancellationToken cancellationToken)
    {
        var entry = await _store.GetAsync(entryId, cancellationToken).ConfigureAwait(false);
        if (entry is null || entry.Status == EntryStatus.Resolving)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(entry.MagnetUri) || string.IsNullOrWhiteSpace(entry.InfoHash))
        {
            entry.Status = EntryStatus.Error;
            entry.Error = "The stored magnet link is incomplete.";
            await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);
            return;
        }

        var originalStatus = entry.Status;
        entry.Status = EntryStatus.Resolving;
        entry.Error = null;
        await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);

        ResolveResult result;
        try
        {
            result = await _engine.ResolveAsync(entry, TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            entry.Status = originalStatus;
            await _store.UpdateAsync(entry, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            result = new ResolveResult(false, false, ex.Message, null);
        }

        if (!result.Success || result.Manager is null)
        {
            entry.RetryCount++;
            var permanent = !result.TimedOut && entry.RetryCount >= MaxPermanentRetries;
            entry.Status = permanent ? EntryStatus.Error : EntryStatus.AwaitingMetadata;
            entry.Error = result.Error ?? "The torrent metadata is unavailable.";
            await _store.UpdateAsync(entry, CancellationToken.None).ConfigureAwait(false);

            if (result.TimedOut)
            {
                _logger.LogInformation(
                    "Magnetify is still waiting for peers for {InfoHash} (attempt {Attempt}).",
                    entry.InfoHash,
                    entry.RetryCount);
            }
            else
            {
                _logger.LogWarning("Magnetify could not resolve {InfoHash}: {Error}", entry.InfoHash, entry.Error);
            }

            return;
        }

        var manager = result.Manager;

        try
        {
            var torrentName = FirstNonEmpty(manager.Name, entry.TorrentName, entry.DisplayName, "Magnetify");
            var files = manager.Files
                .Select((file, index) => new TorrentFileInfo(index, file.Path.Replace('\\', '/'), file.Length))
                .ToList();

            var classification = MediaClassifier.Classify(
                torrentName,
                files,
                entry.Kind,
                entry.DisplayName,
                entry.SeriesNameOverride,
                entry.SeasonOverride);

            if (!classification.Files.Any(file => file.Role == EntryFileRole.Video))
            {
                await _libraryWriter.RemoveAsync(entry, cancellationToken).ConfigureAwait(false);
                entry.LibraryFiles = [];
                entry.TotalSize = classification.TotalSize;
                entry.Files = classification.Files.ToList();
                entry.Status = EntryStatus.Error;
                entry.Error = "No playable video files were found in this torrent.";
                entry.RetryCount = 0;
                entry.LastSyncedUtc = DateTimeOffset.UtcNow;
                await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);
                _logger.LogWarning(
                    "Magnetify found no playable video in {InfoHash}; the entry was kept for diagnostics.",
                    entry.InfoHash);
                return;
            }

            entry.TorrentName = torrentName;
            entry.Kind = classification.Kind;
            entry.SeriesName = classification.SeriesName;
            entry.MovieTitle = classification.MovieTitle;
            entry.Year ??= classification.Year;
            entry.TotalSize = classification.TotalSize;
            entry.Files = classification.Files.ToList();
            entry.Status = EntryStatus.Ready;
            entry.Error = null;
            entry.RetryCount = 0;
            entry.LastSyncedUtc = DateTimeOffset.UtcNow;

            entry.LibraryFiles = await _libraryWriter.WriteAsync(entry, cancellationToken).ConfigureAwait(false);
            await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);

            await _engine.ApplyPrioritiesAsync(entry, cancellationToken).ConfigureAwait(false);
            await _engine.SaveMetadataAsync(entry, cancellationToken).ConfigureAwait(false);
            _libraryWriter.QueueScan();

            _logger.LogInformation(
                "Magnetify resolved {InfoHash} as {Kind}: {Title} ({FileCount} file(s)).",
                entry.InfoHash,
                entry.Kind,
                entry.Kind == EntryKind.Series ? entry.SeriesName : entry.MovieTitle,
                entry.Files.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            entry.Status = originalStatus;
            await _store.UpdateAsync(entry, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            entry.Status = EntryStatus.Error;
            entry.Error = ex.Message;
            await _store.UpdateAsync(entry, CancellationToken.None).ConfigureAwait(false);
            _logger.LogError(ex, "Magnetify failed to build the library files for {InfoHash}.", entry.InfoHash);
        }
    }

    private static string? Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "Magnetify";

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();

        try
        {
            // Give the worker a moment to observe cancellation before the
            // semaphore is disposed. The worker is a singleton that lives for the
            // lifetime of the server, so this only runs during shutdown.
            _worker?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is AggregateException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Magnetify's sync worker did not stop before shutdown.");
        }

        _shutdown.Dispose();
        _signal.Dispose();
    }
}
