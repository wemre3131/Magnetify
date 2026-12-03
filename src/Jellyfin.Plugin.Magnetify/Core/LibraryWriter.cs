using System.Globalization;
using System.Text;
using System.Xml;
using Jellyfin.Plugin.Magnetify.Configuration;
using Jellyfin.Plugin.Magnetify.Models;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Writes the <c>.strm</c> shortcuts and metadata that make a magnet entry appear
/// as a normal Jellyfin movie or series.
/// </summary>
public sealed class LibraryWriter
{
    private const string MoviesLibraryName = "Magnetify Movies";
    private const string ShowsLibraryName = "Magnetify Shows";

    private readonly ILibraryManager _libraryManager;
    private readonly IServerApplicationHost _applicationHost;
    private readonly MagnetEngine _engine;
    private readonly ILogger<LibraryWriter> _logger;
    private readonly SemaphoreSlim _libraryGate = new(1, 1);
    private string? _configuredRoot;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryWriter"/> class.
    /// </summary>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="applicationHost">The server application host.</param>
    /// <param name="engine">The torrent engine.</param>
    /// <param name="logger">The logger.</param>
    public LibraryWriter(
        ILibraryManager libraryManager,
        IServerApplicationHost applicationHost,
        MagnetEngine engine,
        ILogger<LibraryWriter> logger)
    {
        _libraryManager = libraryManager;
        _applicationHost = applicationHost;
        _engine = engine;
        _logger = logger;
    }

    /// <summary>
    /// Gets the effective library root.
    /// </summary>
    public string LibraryRoot
    {
        get
        {
            var configured = Configuration.LibraryRoot?.Trim();
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.GetFullPath(configured);
            }

            var storage = Plugin.Instance?.StoragePath
                ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");
            return Path.Combine(storage, "library");
        }
    }

    /// <summary>
    /// Gets the Movies subfolder.
    /// </summary>
    public string MoviesRoot => Path.Combine(LibraryRoot, "Movies");

    /// <summary>
    /// Gets the Shows subfolder.
    /// </summary>
    public string ShowsRoot => Path.Combine(LibraryRoot, "Shows");

    private static PluginConfiguration Configuration
        => Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The Magnetify plugin has not been initialised yet.");

    /// <summary>
    /// Makes sure the library folders exist and are registered with Jellyfin.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task EnsureLibrariesAsync(CancellationToken cancellationToken = default)
    {
        var root = LibraryRoot;
        Directory.CreateDirectory(MoviesRoot);
        Directory.CreateDirectory(ShowsRoot);

        await _libraryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(root, _configuredRoot, StringComparison.Ordinal))
            {
                return;
            }

            await EnsureVirtualFolderAsync(
                MoviesLibraryName,
                CollectionTypeOptions.movies,
                MoviesRoot,
                cancellationToken).ConfigureAwait(false);

            await EnsureVirtualFolderAsync(
                ShowsLibraryName,
                CollectionTypeOptions.tvshows,
                ShowsRoot,
                cancellationToken).ConfigureAwait(false);

            _configuredRoot = root;
            _libraryManager.QueueLibraryScan();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Magnetify could not register its Jellyfin libraries automatically. Add {Root} manually.", root);
        }
        finally
        {
            _libraryGate.Release();
        }
    }

    /// <summary>
    /// Writes (or rewrites) all <c>.strm</c> files for an entry.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The generated library files.</returns>
    public async Task<List<LibraryFile>> WriteAsync(MagnetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await EnsureLibrariesAsync(cancellationToken).ConfigureAwait(false);

        var baseUrl = ServerUrl.GetBaseUrl(Configuration, _applicationHost);
        var videos = entry.Files
            .Where(file => file.Role == EntryFileRole.Video)
            .OrderBy(file => file.Season)
            .ThenBy(file => file.Episode)
            .ThenBy(file => file.Part)
            .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (videos.Count == 0)
        {
            await DeleteFilesAsync(entry, cancellationToken).ConfigureAwait(false);
            return [];
        }

        var generated = entry.Kind == EntryKind.Series
            ? await WriteSeriesAsync(entry, videos, baseUrl, cancellationToken).ConfigureAwait(false)
            : await WriteMovieAsync(entry, videos, baseUrl, cancellationToken).ConfigureAwait(false);

        var keep = new HashSet<string>(
            generated.SelectMany(file => new[] { file.StrmPath, file.NfoPath }.Concat(file.SidecarPaths))
                .Where(path => !string.IsNullOrEmpty(path))
                .Select(path => Path.GetFullPath(path)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var old in entry.LibraryFiles)
        {
            await DeleteIfStaleAsync(old.StrmPath, keep).ConfigureAwait(false);
            await DeleteIfStaleAsync(old.NfoPath, keep).ConfigureAwait(false);
            foreach (var sidecar in old.SidecarPaths)
            {
                await DeleteIfStaleAsync(sidecar, keep).ConfigureAwait(false);
            }
        }

        await WriteSidecarsAsync(entry, generated, cancellationToken).ConfigureAwait(false);
        return generated;
    }

    /// <summary>
    /// Copies any newly downloaded subtitle sidecars next to existing shortcuts.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of sidecars present after the refresh.</returns>
    public async Task<int> RefreshSidecarsAsync(MagnetEntry entry, CancellationToken cancellationToken = default)
    {
        if (!Configuration.FetchSidecarSubtitles || entry.LibraryFiles.Count == 0)
        {
            return 0;
        }

        await WriteSidecarsAsync(entry, entry.LibraryFiles, cancellationToken).ConfigureAwait(false);
        return entry.LibraryFiles.Sum(file => file.SidecarPaths.Count);
    }

    /// <summary>
    /// Deletes all generated files for an entry and prunes empty folders.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task RemoveAsync(MagnetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        foreach (var file in entry.LibraryFiles)
        {
            TryDelete(file.StrmPath);
            TryDelete(file.NfoPath);
            foreach (var sidecar in file.SidecarPaths)
            {
                TryDelete(sidecar);
            }
        }

        PruneEmptyFolders();
        _libraryManager.QueueLibraryScan();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Asks Jellyfin to scan its libraries.
    /// </summary>
    public void QueueScan() => _libraryManager.QueueLibraryScan();

    private async Task<List<LibraryFile>> WriteMovieAsync(
        MagnetEntry entry,
        IReadOnlyList<MagnetEntryFile> videos,
        string baseUrl,
        CancellationToken cancellationToken)
    {
        var title = FirstNonEmpty(entry.MovieTitle, entry.DisplayName, entry.TorrentName, "Magnetify Movie");
        var yearSuffix = entry.Year.HasValue
            ? " (" + entry.Year.Value.ToString(CultureInfo.InvariantCulture) + ")"
            : string.Empty;
        var folderName = SafeName(title + yearSuffix);
        var folder = Path.Combine(MoviesRoot, folderName);
        Directory.CreateDirectory(folder);

        var multipleParts = videos.Count > 1;
        var generated = new List<LibraryFile>(videos.Count);
        var sequence = 1;

        foreach (var video in videos)
        {
            var part = video.Part ?? (multipleParts ? sequence : 0);
            var suffix = multipleParts
                ? " - cd" + Math.Max(1, part).ToString(CultureInfo.InvariantCulture)
                : string.Empty;
            var baseName = SafeName(title + yearSuffix + suffix);
            var strmPath = Path.Combine(folder, baseName + ".strm");
            var nfoPath = Path.Combine(folder, baseName + ".nfo");

            await WriteStrmAsync(strmPath, ServerUrl.GetStreamUrl(baseUrl, entry.StreamToken, video.Index), cancellationToken)
                .ConfigureAwait(false);

            await WriteMovieNfoAsync(nfoPath, entry, title, cancellationToken).ConfigureAwait(false);

            generated.Add(new LibraryFile
            {
                FileIndex = video.Index,
                StrmPath = strmPath,
                NfoPath = nfoPath
            });

            sequence++;
        }

        return generated;
    }

    private async Task<List<LibraryFile>> WriteSeriesAsync(
        MagnetEntry entry,
        IReadOnlyList<MagnetEntryFile> videos,
        string baseUrl,
        CancellationToken cancellationToken)
    {
        var seriesName = FirstNonEmpty(entry.SeriesName, entry.SeriesNameOverride, entry.DisplayName, entry.TorrentName, "Magnetify Series");
        var seriesYear = entry.Year.HasValue
            ? " (" + entry.Year.Value.ToString(CultureInfo.InvariantCulture) + ")"
            : string.Empty;
        var seriesFolder = Path.Combine(ShowsRoot, SafeName(seriesName + seriesYear));
        Directory.CreateDirectory(seriesFolder);

        var generated = new List<LibraryFile>(videos.Count);

        foreach (var video in videos)
        {
            var season = video.Season ?? 1;
            var episode = video.Episode ?? 1;
            var seasonFolder = Path.Combine(seriesFolder, "Season " + season.ToString("D2", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(seasonFolder);

            var episodeCode = "S" + season.ToString("D2", CultureInfo.InvariantCulture)
                + "E" + episode.ToString("D2", CultureInfo.InvariantCulture);
            if (video.EndEpisode is int endEpisode && endEpisode > episode)
            {
                episodeCode += "-E" + endEpisode.ToString("D2", CultureInfo.InvariantCulture);
            }

            var episodeTitle = FirstNonEmpty(video.Title, "Episode " + episode.ToString(CultureInfo.InvariantCulture));
            var baseName = SafeName(seriesName + " - " + episodeCode + " - " + episodeTitle);
            var strmPath = Path.Combine(seasonFolder, baseName + ".strm");
            var nfoPath = Path.Combine(seasonFolder, baseName + ".nfo");

            await WriteStrmAsync(strmPath, ServerUrl.GetStreamUrl(baseUrl, entry.StreamToken, video.Index), cancellationToken)
                .ConfigureAwait(false);
            await WriteEpisodeNfoAsync(nfoPath, entry, seriesName, season, episode, episodeTitle, cancellationToken)
                .ConfigureAwait(false);

            generated.Add(new LibraryFile
            {
                FileIndex = video.Index,
                StrmPath = strmPath,
                NfoPath = nfoPath
            });
        }

        return generated;
    }

    private async Task WriteSidecarsAsync(
        MagnetEntry entry,
        IReadOnlyList<LibraryFile> libraryFiles,
        CancellationToken cancellationToken)
    {
        if (!Configuration.FetchSidecarSubtitles)
        {
            return;
        }

        foreach (var subtitle in entry.Files.Where(file => file.Role == EntryFileRole.Subtitle))
        {
            var video = entry.Files.FirstOrDefault(file =>
                file.Role == EntryFileRole.Video
                && string.Equals(Normalize(file.Path), Normalize(subtitle.SubtitleForPath), StringComparison.OrdinalIgnoreCase));
            if (video is null)
            {
                continue;
            }

            var libraryFile = libraryFiles.FirstOrDefault(file => file.FileIndex == video.Index);
            if (libraryFile is null)
            {
                continue;
            }

            var source = _engine.TryGetCachedFilePath(entry, subtitle.Index);
            if (source is null || source.EndsWith(".!mt", StringComparison.OrdinalIgnoreCase))
            {
                // Only publish subtitles that finished downloading.
                continue;
            }

            var extension = Path.GetExtension(subtitle.Path);
            if (string.IsNullOrEmpty(extension))
            {
                extension = ".srt";
            }

            var language = string.IsNullOrWhiteSpace(subtitle.Language) ? "und" : subtitle.Language;
            var directory = Path.GetDirectoryName(libraryFile.StrmPath);
            if (string.IsNullOrEmpty(directory))
            {
                continue;
            }

            var destination = Path.Combine(
                directory,
                Path.GetFileNameWithoutExtension(libraryFile.StrmPath) + "." + language + extension);

            try
            {
                if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                {
                    await CopyFileAsync(source, destination, cancellationToken).ConfigureAwait(false);
                }

                if (!libraryFile.SidecarPaths.Contains(destination, StringComparer.OrdinalIgnoreCase))
                {
                    libraryFile.SidecarPaths.Add(destination);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Magnetify could not copy subtitle {Source}.", source);
            }
        }
    }

    private async Task EnsureVirtualFolderAsync(
        string name,
        CollectionTypeOptions collectionType,
        string path,
        CancellationToken cancellationToken)
    {
        var existing = _libraryManager.GetVirtualFolders()
            .FirstOrDefault(folder => string.Equals(folder.Name, name, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            var options = new LibraryOptions
            {
                PathInfos = [new MediaPathInfo(path)],
                EnableRealtimeMonitor = false,
                EnableInternetProviders = true
            };

            await _libraryManager.AddVirtualFolder(name, collectionType, options, refreshLibrary: false)
                .ConfigureAwait(false);
            _logger.LogInformation("Magnetify created the {Name} library at {Path}.", name, path);
            return;
        }

        var locations = existing.Locations ?? [];
        if (!locations.Any(location => string.Equals(Path.GetFullPath(location), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
        {
            _libraryManager.AddMediaPath(name, new MediaPathInfo(path));
            _logger.LogInformation("Magnetify added {Path} to the {Name} library.", path, name);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task WriteStrmAsync(string path, string url, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(path, url + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteMovieNfoAsync(
        string path,
        MagnetEntry entry,
        string title,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 16 * 1024, useAsync: true);
        await using var writer = XmlWriter.Create(stream, CreateXmlSettings());
        await writer.WriteStartDocumentAsync().ConfigureAwait(false);
        await writer.WriteStartElementAsync(null, "movie", null).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "title", null, title).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "originaltitle", null, title).ConfigureAwait(false);
        if (entry.Year.HasValue)
        {
            await writer.WriteElementStringAsync(null, "year", null, entry.Year.Value.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }

        await writer.WriteElementStringAsync(null, "plot", null, "Streamed on demand by Magnetify.").ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "studio", null, "Magnetify").ConfigureAwait(false);
        await writer.WriteStartElementAsync(null, "uniqueid", null).ConfigureAwait(false);
        await writer.WriteAttributeStringAsync(null, "type", null, "magnetify").ConfigureAwait(false);
        await writer.WriteStringAsync(entry.Id.ToString("D", CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await writer.WriteEndElementAsync().ConfigureAwait(false);
        await writer.WriteEndElementAsync().ConfigureAwait(false);
        await writer.WriteEndDocumentAsync().ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task WriteEpisodeNfoAsync(
        string path,
        MagnetEntry entry,
        string seriesName,
        int season,
        int episode,
        string episodeTitle,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 16 * 1024, useAsync: true);
        await using var writer = XmlWriter.Create(stream, CreateXmlSettings());
        await writer.WriteStartDocumentAsync().ConfigureAwait(false);
        await writer.WriteStartElementAsync(null, "episodedetails", null).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "title", null, episodeTitle).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "showtitle", null, seriesName).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "season", null, season.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "episode", null, episode.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await writer.WriteElementStringAsync(null, "plot", null, "Streamed on demand by Magnetify.").ConfigureAwait(false);
        await writer.WriteStartElementAsync(null, "uniqueid", null).ConfigureAwait(false);
        await writer.WriteAttributeStringAsync(null, "type", null, "magnetify").ConfigureAwait(false);
        await writer.WriteStringAsync(entry.Id.ToString("D", CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await writer.WriteEndElementAsync().ConfigureAwait(false);
        await writer.WriteEndElementAsync().ConfigureAwait(false);
        await writer.WriteEndDocumentAsync().ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static XmlWriterSettings CreateXmlSettings()
        => new()
        {
            Async = true,
            Indent = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            CloseOutput = false
        };

    private async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteFilesAsync(MagnetEntry entry, CancellationToken cancellationToken)
    {
        await RemoveAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    private static Task DeleteIfStaleAsync(string? path, HashSet<string> keep)
    {
        if (string.IsNullOrEmpty(path))
        {
            return Task.CompletedTask;
        }

        if (!keep.Contains(Path.GetFullPath(path)))
        {
            TryDelete(path);
        }

        return Task.CompletedTask;
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A user may have the file open; the next scan will retry.
        }
    }

    private void PruneEmptyFolders()
    {
        foreach (var root in new[] { MoviesRoot, ShowsRoot })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(path => path.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        Directory.Delete(directory);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Leave folders that could not be removed.
                }
            }
        }
    }

    private static string SafeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Magnetify";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is '\r' or '\n' or '\t')
            {
                builder.Append(' ');
            }
            else if (Array.IndexOf(invalid, character) >= 0 || char.IsControl(character))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(character);
            }
        }

        var cleaned = builder.ToString();
        while (cleaned.Contains("  ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        }

        cleaned = cleaned.Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0)
        {
            cleaned = "Magnetify";
        }

        return cleaned.Length <= 120 ? cleaned : cleaned[..120].TrimEnd('.', ' ');
    }

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "Magnetify";

    private static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/').TrimStart('/');
}
