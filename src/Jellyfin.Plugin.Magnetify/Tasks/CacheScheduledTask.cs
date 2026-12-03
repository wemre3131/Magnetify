using Jellyfin.Plugin.Magnetify.Core;
using Jellyfin.Plugin.Magnetify.Models;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Tasks;

/// <summary>
/// Closes idle streams, publishes subtitle sidecars that finished downloading and
/// evicts cache data according to the configured age and size limits.
/// </summary>
public sealed class CacheScheduledTask : IScheduledTask
{
    private readonly CacheEvictionService _cache;
    private readonly StreamSessionRegistry _sessions;
    private readonly MagnetStore _store;
    private readonly LibraryWriter _libraryWriter;
    private readonly ILogger<CacheScheduledTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CacheScheduledTask"/> class.
    /// </summary>
    /// <param name="cache">The cache eviction service.</param>
    /// <param name="sessions">The stream session registry.</param>
    /// <param name="store">The magnet store.</param>
    /// <param name="libraryWriter">The library writer.</param>
    /// <param name="logger">The logger.</param>
    public CacheScheduledTask(
        CacheEvictionService cache,
        StreamSessionRegistry sessions,
        MagnetStore store,
        LibraryWriter libraryWriter,
        ILogger<CacheScheduledTask> logger)
    {
        _cache = cache;
        _sessions = sessions;
        _store = store;
        _libraryWriter = libraryWriter;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Clean the magnet cache";

    /// <inheritdoc />
    public string Key => "MagnetifyCache";

    /// <inheritdoc />
    public string Description =>
        "Closes idle stream sessions, copies newly downloaded subtitles next to their shortcuts and evicts old or oversized torrent data.";

    /// <inheritdoc />
    public string Category => "Magnetify";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(0);

        var configuration = Plugin.Instance?.Configuration;
        var idleMinutes = Math.Clamp(configuration?.StreamIdleTimeoutMinutes ?? 20, 1, 24 * 60);
        var closed = _sessions.CloseIdle(TimeSpan.FromMinutes(idleMinutes));
        if (closed > 0)
        {
            _logger.LogInformation("Magnetify closed {Count} idle stream session(s).", closed);
        }

        progress.Report(20);
        await RefreshSidecarsAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(50);

        var result = await _cache.EvictAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);

        _logger.LogInformation(
            "Magnetify cache sweep kept {TotalBytes} bytes, evicted {EvictedEntries} entr(ies) and removed {Orphans} orphaned director(ies).",
            result.TotalBytes,
            result.EvictedEntries,
            result.OrphanedDirectories);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromMinutes(30).Ticks
            }
        ];
    }

    private async Task RefreshSidecarsAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.FetchSidecarSubtitles != true)
        {
            return;
        }

        var entries = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.Status != EntryStatus.Ready
                || entry.LibraryFiles.Count == 0
                || !entry.Files.Any(file => file.Role == EntryFileRole.Subtitle))
            {
                continue;
            }

            var before = entry.LibraryFiles.Sum(file => file.SidecarPaths.Count);
            var after = await _libraryWriter.RefreshSidecarsAsync(entry, cancellationToken).ConfigureAwait(false);
            if (after != before)
            {
                await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);
                _libraryWriter.QueueScan();
            }
        }
    }
}
