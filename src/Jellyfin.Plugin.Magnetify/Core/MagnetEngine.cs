using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Jellyfin.Plugin.Magnetify.Configuration;
using Jellyfin.Plugin.Magnetify.Models;
using Microsoft.Extensions.Logging;
using MonoTorrent;
using MonoTorrent.Client;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Hosts the shared MonoTorrent engine used by every magnet entry. The engine is
/// created lazily and rebuilt when the relevant settings change.
/// </summary>
public sealed class MagnetEngine : IDisposable
{
    private readonly MagnetStore _store;
    private readonly StreamSessionRegistry _sessions;
    private readonly ILogger<MagnetEngine> _logger;
    private readonly SemaphoreSlim _engineGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TorrentHost> _torrents = new(StringComparer.OrdinalIgnoreCase);
    private ClientEngine? _engine;
    private string? _engineSignature;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="MagnetEngine"/> class.
    /// </summary>
    /// <param name="store">The magnet entry store.</param>
    /// <param name="sessions">The stream session registry.</param>
    /// <param name="logger">The logger.</param>
    public MagnetEngine(MagnetStore store, StreamSessionRegistry sessions, ILogger<MagnetEngine> logger)
    {
        _store = store;
        _sessions = sessions;
        _logger = logger;
    }

    /// <summary>
    /// Gets the effective cache root.
    /// </summary>
    public string CacheRoot
    {
        get
        {
            var configured = Configuration.CacheDirectory?.Trim();
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.GetFullPath(configured);
            }

            var storage = Plugin.Instance?.StoragePath
                ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");
            return Path.Combine(storage, "cache");
        }
    }

    private static PluginConfiguration Configuration
        => Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");

    /// <summary>
    /// Gets the per-entry torrent data directory.
    /// </summary>
    /// <param name="entry">The magnet entry.</param>
    /// <returns>The absolute directory.</returns>
    public string GetTorrentDirectory(MagnetEntry entry)
        => Path.Combine(CacheRoot, "torrents", entry.InfoHash.ToLowerInvariant());

    /// <summary>
    /// Gets the durable metadata path for an entry. This file survives cache eviction.
    /// </summary>
    /// <param name="entry">The magnet entry.</param>
    /// <returns>The absolute path.</returns>
    public string GetMetadataPath(MagnetEntry entry)
    {
        var storage = Plugin.Instance?.StoragePath
            ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");
        return Path.Combine(storage, "metadata", entry.InfoHash.ToLowerInvariant() + ".torrent");
    }

    /// <summary>
    /// Resolves the torrent metadata, if needed, and classifies nothing itself.
    /// </summary>
    /// <param name="entry">The entry to resolve.</param>
    /// <param name="timeout">How long to wait for metadata from the swarm.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The resolution result.</returns>
    public async Task<ResolveResult> ResolveAsync(
        MagnetEntry entry,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        TorrentHost host;
        try
        {
            host = await GetOrCreateHostAsync(entry, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Magnetify could not register torrent {InfoHash}.", entry.InfoHash);
            return new ResolveResult(false, false, ex.Message, null);
        }

        await host.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!host.Manager.HasMetadata)
            {
                if (host.Manager.State == TorrentState.Stopped)
                {
                    await host.Manager.StartAsync().ConfigureAwait(false);
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);
                try
                {
                    await host.Manager.WaitForMetadataAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new ResolveResult(false, true, "No peers supplied the torrent metadata yet.", host.Manager);
                }
            }

            if (!host.Manager.HasMetadata)
            {
                return new ResolveResult(false, true, "The torrent metadata is not available yet.", host.Manager);
            }

            var managerError = host.Manager.Error;
            if (managerError is not null)
            {
                return new ResolveResult(false, false, managerError.Exception.Message, host.Manager);
            }

            await SaveMetadataAsync(entry, host.Manager).ConfigureAwait(false);

            if (!_sessions.HasOpenStream(entry.Id))
            {
                await ApplyPrioritiesLockedAsync(host.Manager, entry, null).ConfigureAwait(false);
                await StopIfIdleAsync(entry, host.Manager).ConfigureAwait(false);
            }

            return new ResolveResult(true, false, null, host.Manager);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Magnetify failed to resolve {InfoHash}.", entry.InfoHash);
            return new ResolveResult(false, false, ex.Message, host.Manager);
        }
        finally
        {
            host.Gate.Release();
        }
    }

    /// <summary>
    /// Applies the current download policy to a running torrent.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task ApplyPrioritiesAsync(MagnetEntry entry, CancellationToken cancellationToken)
    {
        var key = entry.InfoHash.ToLowerInvariant();
        if (!_torrents.TryGetValue(key, out var host))
        {
            return;
        }

        await host.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyPrioritiesLockedAsync(host.Manager, entry, null).ConfigureAwait(false);
        }
        finally
        {
            host.Gate.Release();
        }
    }

    /// <summary>
    /// Switches between lazy streaming and a full download for an entry.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task UpdateDownloadModeAsync(MagnetEntry entry, CancellationToken cancellationToken)
    {
        var key = entry.InfoHash.ToLowerInvariant();
        if (!_torrents.TryGetValue(key, out var host))
        {
            return;
        }

        await host.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!host.Manager.HasMetadata)
            {
                return;
            }

            await ApplyPrioritiesLockedAsync(host.Manager, entry, null).ConfigureAwait(false);

            if (entry.DownloadAll || entry.Pinned)
            {
                if (host.Manager.State == TorrentState.Stopped)
                {
                    await host.Manager.StartAsync().ConfigureAwait(false);
                }
            }
            else
            {
                await StopIfIdleAsync(entry, host.Manager).ConfigureAwait(false);
            }
        }
        finally
        {
            host.Gate.Release();
        }
    }

    /// <summary>
    /// Opens a seekable stream for one file. Multiple HTTP readers on the same file
    /// share one underlying MonoTorrent stream.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="file">The file description from the entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The per-request stream.</returns>
    public async Task<Stream> OpenStreamAsync(
        MagnetEntry entry,
        MagnetEntryFile file,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(file);

        var host = await GetOrCreateHostAsync(entry, cancellationToken).ConfigureAwait(false);

        if (!host.Manager.HasMetadata)
        {
            var resolution = await ResolveAsync(entry, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            if (!resolution.Success)
            {
                throw new InvalidOperationException(resolution.Error ?? "Torrent metadata is unavailable.");
            }
        }

        ITorrentManagerFile torrentFile;

        await host.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            torrentFile = FindTorrentFile(host.Manager, file)
                ?? throw new FileNotFoundException("The requested file is no longer part of the torrent.", file.Path);

            await ApplyPrioritiesLockedAsync(host.Manager, entry, file.Index).ConfigureAwait(false);

            if (host.Manager.State == TorrentState.Stopped)
            {
                await host.Manager.StartAsync().ConfigureAwait(false);
            }
            else if (host.Manager.State == TorrentState.Error)
            {
                throw new InvalidOperationException(host.Manager.Error?.Exception.Message ?? "The torrent is in an error state.");
            }
        }
        finally
        {
            host.Gate.Release();
        }

        await _store.TouchAsync(entry.Id, cancellationToken).ConfigureAwait(false);

        return await _sessions.OpenAsync(
            entry.Id,
            file.Index,
            innerToken =>
            {
                var provider = host.Manager.StreamProvider
                    ?? throw new InvalidOperationException("The torrent was not added in streaming mode.");
                return provider.CreateStreamAsync(torrentFile, prebuffer: true, innerToken);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops and unregisters an entry's torrent without deleting its cache.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="deleteData">Whether the cached torrent data should be deleted.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task RemoveEntryAsync(MagnetEntry entry, bool deleteData, CancellationToken cancellationToken)
    {
        _sessions.CloseEntry(entry.Id);

        var key = entry.InfoHash.ToLowerInvariant();
        if (_torrents.TryRemove(key, out var host))
        {
            await host.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopManagerAsync(host.Manager).ConfigureAwait(false);
                if (_engine is not null)
                {
                    await _engine.RemoveAsync(host.Manager, RemoveMode.KeepAllData).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Magnetify could not unregister torrent {InfoHash} cleanly.", entry.InfoHash);
            }
            finally
            {
                host.Gate.Release();
                host.Dispose();
            }
        }

        if (deleteData)
        {
            DeleteTorrentDirectory(entry);
        }
    }

    /// <summary>
    /// Deletes the cached torrent data for an entry, keeping its metadata and library shortcuts.
    /// </summary>
    /// <param name="entry">The entry.</param>
    public void DeleteTorrentDirectory(MagnetEntry entry)
    {
        var directory = GetTorrentDirectory(entry);
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Magnetify could not delete {Directory}.", directory);
        }
    }

    /// <summary>
    /// Measures allocated disk usage for an entry.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The allocated bytes.</returns>
    public long GetCacheBytes(MagnetEntry entry)
        => DiskUsage.GetPathBytes(GetTorrentDirectory(entry));

    /// <summary>
    /// Gets the filesystem path of a cached file, if it exists.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="fileIndex">The torrent file index.</param>
    /// <returns>The path, or <see langword="null"/>.</returns>
    public string? TryGetCachedFilePath(MagnetEntry entry, int fileIndex)
    {
        var key = entry.InfoHash.ToLowerInvariant();
        if (!_torrents.TryGetValue(key, out var host) || !host.Manager.HasMetadata)
        {
            return null;
        }

        var file = host.Manager.Files.FirstOrDefault(f => FindDescriptor(entry, f)?.Index == fileIndex);
        if (file is null)
        {
            return null;
        }

        if (File.Exists(file.DownloadCompleteFullPath))
        {
            return file.DownloadCompleteFullPath;
        }

        if (File.Exists(file.DownloadIncompleteFullPath))
        {
            return file.DownloadIncompleteFullPath;
        }

        return null;
    }

    /// <summary>
    /// Copies the engine's metadata file into durable plugin storage.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task SaveMetadataAsync(MagnetEntry entry, CancellationToken cancellationToken = default)
    {
        var key = entry.InfoHash.ToLowerInvariant();
        if (!_torrents.TryGetValue(key, out var host) || !host.Manager.HasMetadata)
        {
            return;
        }

        await SaveMetadataAsync(entry, host.Manager).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets a status snapshot for the dashboard.
    /// </summary>
    /// <returns>The engine status.</returns>
    public EngineStatus GetStatus()
    {
        var engine = _engine;
        return new EngineStatus(
            engine is not null,
            _torrents.Count,
            _sessions.OpenEntryCount,
            _sessions.ReaderCount,
            engine?.TotalDownloadRate ?? 0,
            engine?.TotalUploadRate ?? 0);
    }

    private async Task<TorrentHost> GetOrCreateHostAsync(MagnetEntry entry, CancellationToken cancellationToken)
    {
        var engine = await GetEngineAsync(cancellationToken).ConfigureAwait(false);
        var key = entry.InfoHash.ToLowerInvariant();

        if (_torrents.TryGetValue(key, out var existing) && ReferenceEquals(existing.Manager.Engine, engine))
        {
            return existing;
        }

        var magnet = MagnetLink.Parse(entry.MagnetUri);
        var savePath = GetTorrentDirectory(entry);
        Directory.CreateDirectory(savePath);

        var metadataPath = GetMetadataPath(entry);
        TorrentManager manager;
        if (File.Exists(metadataPath))
        {
            try
            {
                manager = await engine.AddStreamingAsync(metadataPath, savePath, CreateTorrentSettings()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Magnetify could not load cached metadata for {InfoHash}; using the magnet link.", entry.InfoHash);
                manager = await engine.AddStreamingAsync(magnet, savePath, CreateTorrentSettings()).ConfigureAwait(false);
            }
        }
        else
        {
            manager = await engine.AddStreamingAsync(magnet, savePath, CreateTorrentSettings()).ConfigureAwait(false);
        }

        var host = new TorrentHost(manager);
        if (_torrents.TryGetValue(key, out var raced) && ReferenceEquals(raced.Manager.Engine, engine))
        {
            await StopManagerAsync(manager).ConfigureAwait(false);
            await engine.RemoveAsync(manager, RemoveMode.KeepAllData).ConfigureAwait(false);
            return raced;
        }

        _torrents[key] = host;
        return host;
    }

    private async Task<ClientEngine> GetEngineAsync(CancellationToken cancellationToken)
    {
        await _engineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var signature = BuildEngineSignature();
            if (_engine is not null && string.Equals(signature, _engineSignature, StringComparison.Ordinal))
            {
                return _engine;
            }

            if (_engine is not null)
            {
                await ShutdownEngineLockedAsync().ConfigureAwait(false);
            }

            _engine = CreateEngine();
            _engineSignature = signature;
            _logger.LogInformation("Magnetify started its BitTorrent engine (cache: {CacheRoot}).", CacheRoot);
            return _engine;
        }
        finally
        {
            _engineGate.Release();
        }
    }

    private ClientEngine CreateEngine()
    {
        var configuration = Configuration;
        var settings = new EngineSettingsBuilder
        {
            CacheDirectory = Path.Combine(CacheRoot, "engine"),
            UsePartialFiles = true,
            AllowPortForwarding = configuration.EnablePortForwarding,
            AllowLocalPeerDiscovery = true,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            MaximumConnections = 200,
            DhtEndPoint = configuration.EnableDht ? new IPEndPoint(IPAddress.Any, 0) : null,
            ListenEndPoints = new Dictionary<string, IPEndPoint>(StringComparer.Ordinal)
            {
                ["ipv4"] = new IPEndPoint(IPAddress.Any, configuration.ListenPort)
            }
        };

        if (configuration.MaxDownloadRateMbps > 0)
        {
            settings.MaximumDownloadRate = configuration.MaxDownloadRateMbps * 1024 * 1024 / 8;
        }

        try
        {
            return new ClientEngine(settings.ToSettings());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Magnetify could not bind BitTorrent port {Port}; retrying with a random port.", configuration.ListenPort);
            settings.ListenEndPoints["ipv4"] = new IPEndPoint(IPAddress.Any, 0);
            return new ClientEngine(settings.ToSettings());
        }
    }

    private TorrentSettings CreateTorrentSettings()
    {
        var configuration = Configuration;
        var builder = new TorrentSettingsBuilder
        {
            AllowDht = configuration.EnableDht,
            AllowPeerExchange = true,
            AllowInitialSeeding = false,
            CreateContainingDirectory = true,
            MaximumConnections = Math.Max(1, configuration.MaxConnectionsPerTorrent)
        };

        if (configuration.MaxDownloadRateMbps > 0)
        {
            builder.MaximumDownloadRate = configuration.MaxDownloadRateMbps * 1024 * 1024 / 8;
        }

        return builder.ToSettings();
    }

    private async Task ApplyPrioritiesLockedAsync(
        TorrentManager manager,
        MagnetEntry entry,
        int? targetFileIndex)
    {
        if (!manager.HasMetadata)
        {
            return;
        }

        if (!targetFileIndex.HasValue && _sessions.HasOpenStream(entry.Id))
        {
            // Never starve a file that is currently being streamed.
            return;
        }

        var configuration = Configuration;
        var downloadEverything = entry.DownloadAll || entry.Pinned;

        foreach (var file in manager.Files)
        {
            var descriptor = FindDescriptor(entry, file);
            Priority priority;

            if (downloadEverything)
            {
                priority = Priority.Normal;
            }
            else if (targetFileIndex.HasValue && descriptor?.Index == targetFileIndex.Value)
            {
                priority = Priority.Normal;
            }
            else if (descriptor?.Role == EntryFileRole.Subtitle && configuration.FetchSidecarSubtitles)
            {
                priority = Priority.Normal;
            }
            else
            {
                priority = Priority.DoNotDownload;
            }

            await manager.SetFilePriorityAsync(file, priority).ConfigureAwait(false);
        }
    }

    private async Task StopIfIdleAsync(MagnetEntry entry, TorrentManager manager)
    {
        if (_sessions.HasOpenStream(entry.Id))
        {
            return;
        }

        await StopManagerAsync(manager).ConfigureAwait(false);
    }

    private async Task StopManagerAsync(TorrentManager manager)
    {
        if (manager.State is TorrentState.Stopped or TorrentState.Stopping)
        {
            return;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await manager.StopAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt == 0)
            {
                _logger.LogDebug(ex, "Magnetify will retry stopping a torrent.");
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }

    private async Task SaveMetadataAsync(MagnetEntry entry, TorrentManager manager)
    {
        if (!manager.HasMetadata)
        {
            return;
        }

        var source = manager.MetadataPath;
        var destination = GetMetadataPath(entry);
        if (string.IsNullOrEmpty(source) || !File.Exists(source))
        {
            return;
        }

        try
        {
            var folder = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            await Task.Run(() => File.Copy(source, destination, overwrite: true)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Magnetify could not save metadata for {InfoHash}.", entry.InfoHash);
        }
    }

    private async Task ShutdownEngineLockedAsync()
    {
        _sessions.CloseAll();

        foreach (var host in _torrents.Values)
        {
            try
            {
                await host.Gate.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                try
                {
                    await StopManagerAsync(host.Manager).ConfigureAwait(false);
                }
                finally
                {
                    host.Gate.Release();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Magnetify could not stop a torrent while rebuilding the engine.");
            }
            finally
            {
                host.Dispose();
            }
        }

        _torrents.Clear();
        _engine?.Dispose();
        _engine = null;
        _engineSignature = null;
    }

    private string BuildEngineSignature()
    {
        var configuration = Configuration;
        return string.Join(
            '|',
            CacheRoot,
            configuration.ListenPort.ToString(CultureInfo.InvariantCulture),
            configuration.MaxDownloadRateMbps.ToString(CultureInfo.InvariantCulture),
            configuration.MaxConnectionsPerTorrent.ToString(CultureInfo.InvariantCulture),
            configuration.EnableDht.ToString(),
            configuration.EnablePortForwarding.ToString());
    }

    private static ITorrentManagerFile? FindTorrentFile(TorrentManager manager, MagnetEntryFile entryFile)
    {
        var byPath = manager.Files.FirstOrDefault(file =>
            string.Equals(NormalizePath(file.Path), NormalizePath(entryFile.Path), StringComparison.OrdinalIgnoreCase)
            && file.Length == entryFile.Length);

        byPath ??= manager.Files.FirstOrDefault(file =>
            string.Equals(NormalizePath(file.Path), NormalizePath(entryFile.Path), StringComparison.OrdinalIgnoreCase));

        if (byPath is null && entryFile.Index >= 0 && entryFile.Index < manager.Files.Count)
        {
            byPath = manager.Files[entryFile.Index];
        }

        return byPath;
    }

    private static MagnetEntryFile? FindDescriptor(MagnetEntry entry, ITorrentManagerFile file)
    {
        return entry.Files.FirstOrDefault(descriptor =>
            string.Equals(NormalizePath(descriptor.Path), NormalizePath(file.Path), StringComparison.OrdinalIgnoreCase)
            && (descriptor.Length == 0 || descriptor.Length == file.Length));
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/').TrimStart('/');

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            ShutdownEngineLockedAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Magnetify engine shutdown encountered an error.");
        }

        _engineGate.Dispose();
    }

    private sealed class TorrentHost : IDisposable
    {
        public TorrentHost(TorrentManager manager)
        {
            Manager = manager;
        }

        public TorrentManager Manager { get; }

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public void Dispose() => Gate.Dispose();
    }
}

/// <summary>
/// The outcome of a metadata resolution attempt.
/// </summary>
/// <param name="Success">Whether metadata is available.</param>
/// <param name="TimedOut">Whether the failure is a transient metadata timeout.</param>
/// <param name="Error">The human-readable error.</param>
/// <param name="Manager">The torrent manager, when one was created.</param>
public sealed record ResolveResult(bool Success, bool TimedOut, string? Error, TorrentManager? Manager);

/// <summary>
/// A snapshot of the BitTorrent engine.
/// </summary>
/// <param name="Running">Whether the engine has been created.</param>
/// <param name="Torrents">The registered torrent count.</param>
/// <param name="OpenStreamEntries">The number of entries with an open stream.</param>
/// <param name="StreamReaders">The number of connected stream readers.</param>
/// <param name="DownloadRate">The current download rate in bytes per second.</param>
/// <param name="UploadRate">The current upload rate in bytes per second.</param>
public sealed record EngineStatus(
    bool Running,
    int Torrents,
    int OpenStreamEntries,
    int StreamReaders,
    long DownloadRate,
    long UploadRate);
