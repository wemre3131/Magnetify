using Jellyfin.Plugin.Magnetify.Core;
using Jellyfin.Plugin.Magnetify.Models;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Api;

/// <summary>
/// Administrative API used by the Magnetify dashboard page. Every endpoint in this
/// controller requires an elevated Jellyfin user.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("Magnetify")]
[Tags("Magnetify")]
public sealed class MagnetifyController : ControllerBase
{
    private readonly EntrySyncService _syncService;
    private readonly MagnetStore _store;
    private readonly MagnetEngine _engine;
    private readonly CacheEvictionService _cache;
    private readonly LibraryWriter _libraryWriter;
    private readonly StreamSessionRegistry _sessions;
    private readonly ILogger<MagnetifyController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MagnetifyController"/> class.
    /// </summary>
    /// <param name="syncService">The entry sync service.</param>
    /// <param name="store">The magnet store.</param>
    /// <param name="engine">The torrent engine.</param>
    /// <param name="cache">The cache eviction service.</param>
    /// <param name="libraryWriter">The library writer.</param>
    /// <param name="sessions">The stream session registry.</param>
    /// <param name="logger">The logger.</param>
    public MagnetifyController(
        EntrySyncService syncService,
        MagnetStore store,
        MagnetEngine engine,
        CacheEvictionService cache,
        LibraryWriter libraryWriter,
        StreamSessionRegistry sessions,
        ILogger<MagnetifyController> logger)
    {
        _syncService = syncService;
        _store = store;
        _engine = engine;
        _cache = cache;
        _libraryWriter = libraryWriter;
        _sessions = sessions;
        _logger = logger;
    }

    /// <summary>
    /// Lists every stored magnet entry.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entries, newest first.</returns>
    [HttpGet("Entries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MagnetEntryDto>>> GetEntries(CancellationToken cancellationToken)
    {
        var entries = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return Ok(entries.Select(entry => entry.ToDto(includeDetails: false)).ToList());
    }

    /// <summary>
    /// Gets one entry with its classified files and generated library files.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entry.</returns>
    [HttpGet("Entries/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MagnetEntryDto>> GetEntry(Guid id, CancellationToken cancellationToken)
    {
        var entry = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return entry is null ? NotFound() : Ok(entry.ToDto(includeDetails: true));
    }

    /// <summary>
    /// Adds a magnet link and queues it for background resolution.
    /// </summary>
    /// <param name="request">The add request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stored entry and whether it was already present.</returns>
    [HttpPost("Entries")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AddMagnetResultDto>> AddEntry(
        [FromBody] AddMagnetRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.MagnetUri))
        {
            return BadRequest(new { error = "A magnet link is required." });
        }

        if (!Enum.IsDefined(request.Kind))
        {
            return BadRequest(new { error = "Unknown entry kind." });
        }

        try
        {
            var (entry, duplicate) = await _syncService.AddAsync(
                request.MagnetUri,
                request.DisplayName,
                request.Kind,
                request.SeriesName,
                NormalizeSeason(request.Season),
                request.Pinned,
                request.DownloadAll,
                cancellationToken).ConfigureAwait(false);

            var result = new AddMagnetResultDto(entry.ToDto(includeDetails: false), duplicate);
            return duplicate
                ? Ok(result)
                : StatusCode(StatusCodes.Status201Created, result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Changes the overrides or download policy of an entry.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="request">The changes.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The updated entry.</returns>
    [HttpPatch("Entries/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MagnetEntryDto>> UpdateEntry(
        Guid id,
        [FromBody] UpdateMagnetRequest? request,
        CancellationToken cancellationToken)
    {
        var entry = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return NotFound();
        }

        if (request?.Kind is { } kind && !Enum.IsDefined(kind))
        {
            return BadRequest(new { error = "Unknown entry kind." });
        }

        var needsReclassification = false;
        var downloadPolicyChanged = false;

        if (request is not null)
        {
            if (request.DisplayName is not null)
            {
                entry.DisplayName = Clean(request.DisplayName);
                needsReclassification = true;
            }

            if (request.Kind.HasValue)
            {
                entry.Kind = request.Kind.Value;
                needsReclassification = true;
            }

            if (request.SeriesName is not null)
            {
                entry.SeriesNameOverride = Clean(request.SeriesName);
                needsReclassification = true;
            }

            if (request.Season.HasValue)
            {
                entry.SeasonOverride = NormalizeSeason(request.Season);
                needsReclassification = true;
            }

            if (request.Pinned.HasValue)
            {
                entry.Pinned = request.Pinned.Value;
                downloadPolicyChanged = true;
            }

            if (request.DownloadAll.HasValue)
            {
                entry.DownloadAll = request.DownloadAll.Value;
                downloadPolicyChanged = true;
            }
        }

        await _store.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);

        if (downloadPolicyChanged)
        {
            await _engine.UpdateDownloadModeAsync(entry, cancellationToken).ConfigureAwait(false);
        }

        if (needsReclassification)
        {
            await _syncService.RefreshAsync(id, cancellationToken).ConfigureAwait(false);
        }

        var current = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? entry;
        return Ok(current.ToDto(includeDetails: true));
    }

    /// <summary>
    /// Removes an entry and its generated library shortcuts.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="deleteCache">Whether the torrent cache for the entry should be deleted.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>No content when the entry existed.</returns>
    [HttpDelete("Entries/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteEntry(
        Guid id,
        [FromQuery] bool deleteCache = true,
        CancellationToken cancellationToken = default)
    {
        var removed = await _syncService.RemoveAsync(id, deleteCache, cancellationToken).ConfigureAwait(false);
        return removed ? NoContent() : NotFound();
    }

    /// <summary>
    /// Re-resolves one entry and rewrites its library shortcuts.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Accepted when the entry was queued.</returns>
    [HttpPost("Entries/{id:guid}/Refresh")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RefreshEntry(Guid id, CancellationToken cancellationToken)
    {
        var queued = await _syncService.RefreshAsync(id, cancellationToken).ConfigureAwait(false);
        return queued ? Accepted() : NotFound();
    }

    /// <summary>
    /// Queues every entry for a background refresh.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of queued entries.</returns>
    [HttpPost("Sync")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> SyncAll(CancellationToken cancellationToken)
    {
        var queued = await _syncService.EnqueueAllAsync(cancellationToken).ConfigureAwait(false);
        return Accepted(new { queued });
    }

    /// <summary>
    /// Runs a cache sweep immediately.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The sweep summary.</returns>
    [HttpPost("Cache/Evict")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<CacheEvictionResult>> EvictCache(CancellationToken cancellationToken)
    {
        var result = await _cache.EvictAsync(cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }

    /// <summary>
    /// Returns the engine, cache and stream status used by the dashboard page.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The status snapshot.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<MagnetifyStatusDto>> GetStatus(CancellationToken cancellationToken)
    {
        var entries = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var configuration = Plugin.Instance?.Configuration;
        var limit = configuration is { CacheLimitGigabytes: > 0 }
            ? configuration.CacheLimitGigabytes * 1024L * 1024L * 1024L
            : 0;

        return Ok(new MagnetifyStatusDto
        {
            StoragePath = Plugin.Instance?.StoragePath ?? string.Empty,
            CacheRoot = _engine.CacheRoot,
            LibraryRoot = _libraryWriter.LibraryRoot,
            EntryCount = entries.Count,
            CacheBytes = entries.Sum(entry => entry.CacheBytes),
            CacheLimitBytes = limit,
            Engine = _engine.GetStatus().ToDto(),
            Streams = _sessions.Snapshot().Select(session => session.ToDto()).ToList()
        });
    }

    /// <summary>
    /// Creates or updates the Magnetify Movies and Shows library folders.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The resolved library paths.</returns>
    [HttpPost("Libraries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateLibraries(CancellationToken cancellationToken)
    {
        await _libraryWriter.EnsureLibrariesAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            LibraryRoot = _libraryWriter.LibraryRoot,
            Movies = _libraryWriter.MoviesRoot,
            Shows = _libraryWriter.ShowsRoot
        });
    }

    private static int? NormalizeSeason(int? season)
        => season is > 0 ? season : null;

    private static string? Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
