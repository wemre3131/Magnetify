using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.Magnetify.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// JSON-backed storage for magnet entries. Jellyfin's XML plugin configuration
/// stays untouched so playback state is never rewritten into the configuration
/// file, and the store can be updated while the server is running.
/// </summary>
public sealed class MagnetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly ILogger<MagnetStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<Guid, MagnetEntry> _entries = [];
    private bool _loaded;

    /// <summary>
    /// Initializes a new instance of the <see cref="MagnetStore"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public MagnetStore(ILogger<MagnetStore> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Gets the path of the backing JSON file.
    /// </summary>
    public string FilePath
    {
        get
        {
            var folder = Plugin.Instance?.StoragePath
                ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");
            return Path.Combine(folder, "entries.json");
        }
    }

    /// <summary>
    /// Gets every entry as a detached snapshot.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entries, newest first.</returns>
    public async Task<IReadOnlyList<MagnetEntry>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _entries.Values
                .Select(e => e.Clone())
                .OrderByDescending(e => e.AddedUtc)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Gets a single entry as a detached snapshot.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public async Task<MagnetEntry?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _entries.TryGetValue(id, out var entry) ? entry.Clone() : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Finds an entry by its anonymous stream token.
    /// </summary>
    /// <param name="token">The token from the stream URL.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public async Task<MagnetEntry?> FindByTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entry = _entries.Values.FirstOrDefault(e =>
                string.Equals(e.StreamToken, token, StringComparison.OrdinalIgnoreCase));
            return entry?.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Finds an entry by info hash.
    /// </summary>
    /// <param name="infoHash">The lower-case hexadecimal info hash.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public async Task<MagnetEntry?> FindByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return null;
        }

        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entry = _entries.Values.FirstOrDefault(e =>
                string.Equals(e.InfoHash, infoHash, StringComparison.OrdinalIgnoreCase));
            return entry?.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Adds an entry. An existing entry with the same identifier is replaced.
    /// </summary>
    /// <param name="entry">The entry to add.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stored snapshot.</returns>
    public async Task<MagnetEntry> AddAsync(MagnetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            entry.UpdatedUtc = DateTimeOffset.UtcNow;
            _entries[entry.Id] = entry.Clone();
            await SaveLockedAsync(cancellationToken).ConfigureAwait(false);
            return entry.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Replaces an existing entry.
    /// </summary>
    /// <param name="entry">The updated entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><see langword="true"/> when the entry existed.</returns>
    public async Task<bool> UpdateAsync(MagnetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.ContainsKey(entry.Id))
            {
                return false;
            }

            entry.UpdatedUtc = DateTimeOffset.UtcNow;
            _entries[entry.Id] = entry.Clone();
            await SaveLockedAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes an entry.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><see langword="true"/> when the entry existed.</returns>
    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.Remove(id))
            {
                return false;
            }

            await SaveLockedAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Updates the measured cache size for several entries in one write. Used by
    /// the eviction service so a cache sweep does not rewrite the store once per
    /// entry.
    /// </summary>
    /// <param name="cacheBytes">The measured allocated bytes, keyed by entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task UpdateCacheBytesAsync(
        IReadOnlyDictionary<Guid, long> cacheBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cacheBytes);
        if (cacheBytes.Count == 0)
        {
            return;
        }

        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var changed = false;
            foreach (var pair in cacheBytes)
            {
                if (_entries.TryGetValue(pair.Key, out var entry) && entry.CacheBytes != pair.Value)
                {
                    entry.CacheBytes = pair.Value;
                    changed = true;
                }
            }

            if (changed)
            {
                await SaveLockedAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Records that an entry was streamed, for LRU eviction.
    /// </summary>
    /// <param name="id">The entry identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task TouchAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(id, out var entry))
            {
                return;
            }

            entry.LastAccessedUtc = DateTimeOffset.UtcNow;
            await SaveLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loaded)
            {
                return;
            }

            var path = FilePath;
            if (File.Exists(path))
            {
                try
                {
                    await using var stream = File.OpenRead(path);
                    var document = await JsonSerializer.DeserializeAsync<StoreDocument>(stream, JsonOptions, cancellationToken)
                        .ConfigureAwait(false);

                    if (document?.Entries is not null)
                    {
                        foreach (var entry in document.Entries)
                        {
                            Normalize(entry);
                            _entries[entry.Id] = entry;
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    _logger.LogError(ex, "Magnetify could not read {Path}; starting with an empty store.", path);
                    TryBackUpCorruptStore(path);
                }
            }

            _loaded = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SaveLockedAsync(CancellationToken cancellationToken)
    {
        var path = FilePath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new StoreDocument
        {
            Version = 1,
            Entries = _entries.Values.OrderBy(e => e.AddedUtc).ToList()
        };

        var temporary = path + ".tmp";
        await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static void Normalize(MagnetEntry entry)
    {
        if (entry.Id == Guid.Empty)
        {
            entry.Id = Guid.NewGuid();
        }

        if (string.IsNullOrWhiteSpace(entry.StreamToken))
        {
            entry.StreamToken = Guid.NewGuid().ToString("N");
        }

        entry.Files ??= [];
        entry.LibraryFiles ??= [];

        foreach (var file in entry.Files)
        {
            file.Path = file.Path.Replace('\\', '/');
        }
    }

    private void TryBackUpCorruptStore(string path)
    {
        try
        {
            var backup = path + ".corrupt-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            File.Copy(path, backup, overwrite: true);
            _logger.LogWarning("Magnetify backed up the unreadable store to {Backup}.", backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Magnetify could not back up the unreadable store.");
        }
    }

    private sealed class StoreDocument
    {
        public int Version { get; set; } = 1;

        public List<MagnetEntry> Entries { get; set; } = [];
    }
}
