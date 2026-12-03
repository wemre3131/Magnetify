using Jellyfin.Plugin.Magnetify.Core;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Tasks;

/// <summary>
/// Keeps magnet metadata and generated library shortcuts in sync with the store.
/// The task runs on startup and then every fifteen minutes.
/// </summary>
public sealed class SyncScheduledTask : IScheduledTask
{
    private readonly EntrySyncService _syncService;
    private readonly LibraryWriter _libraryWriter;
    private readonly ILogger<SyncScheduledTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SyncScheduledTask"/> class.
    /// </summary>
    /// <param name="syncService">The entry sync service.</param>
    /// <param name="libraryWriter">The library writer.</param>
    /// <param name="logger">The logger.</param>
    public SyncScheduledTask(
        EntrySyncService syncService,
        LibraryWriter libraryWriter,
        ILogger<SyncScheduledTask> logger)
    {
        _syncService = syncService;
        _libraryWriter = libraryWriter;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Sync magnet entries";

    /// <inheritdoc />
    public string Key => "MagnetifySync";

    /// <inheritdoc />
    public string Description =>
        "Resolves magnet metadata, rebuilds the generated .strm shortcuts and keeps the Jellyfin libraries registered.";

    /// <inheritdoc />
    public string Category => "Magnetify";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(0);

        await _libraryWriter.EnsureLibrariesAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(5);

        var processed = await _syncService.SyncAllAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);

        _logger.LogInformation("Magnetify synced {Count} entr(ies).", processed);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.StartupTrigger
            },
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromMinutes(15).Ticks
            }
        ];
    }
}
