using Jellyfin.Plugin.Magnetify.Core;
using Jellyfin.Plugin.Magnetify.Models;

namespace Jellyfin.Plugin.Magnetify.Api;

/// <summary>
/// Maps internal models to the JSON contracts used by the dashboard page.
/// </summary>
internal static class MagnetifyMapper
{
    public static MagnetEntryDto ToDto(this MagnetEntry entry, bool includeDetails)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new MagnetEntryDto
        {
            Id = entry.Id,
            MagnetUri = entry.MagnetUri,
            InfoHash = entry.InfoHash,
            DisplayName = entry.DisplayName,
            Kind = entry.Kind,
            SeriesNameOverride = entry.SeriesNameOverride,
            SeasonOverride = entry.SeasonOverride,
            SeriesName = entry.SeriesName,
            MovieTitle = entry.MovieTitle,
            Year = entry.Year,
            TorrentName = entry.TorrentName,
            Status = entry.Status,
            Error = entry.Error,
            RetryCount = entry.RetryCount,
            TotalSize = entry.TotalSize,
            CacheBytes = entry.CacheBytes,
            Pinned = entry.Pinned,
            DownloadAll = entry.DownloadAll,
            AddedUtc = entry.AddedUtc,
            UpdatedUtc = entry.UpdatedUtc,
            LastAccessedUtc = entry.LastAccessedUtc,
            LastSyncedUtc = entry.LastSyncedUtc,
            Files = includeDetails ? entry.Files.Select(ToDto).ToList() : null,
            LibraryFiles = includeDetails ? entry.LibraryFiles.Select(ToDto).ToList() : null
        };
    }

    public static MagnetEntryFileDto ToDto(this MagnetEntryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return new MagnetEntryFileDto
        {
            Index = file.Index,
            Path = file.Path,
            Length = file.Length,
            Role = file.Role,
            Season = file.Season,
            Episode = file.Episode,
            EndEpisode = file.EndEpisode,
            Title = file.Title,
            Part = file.Part,
            Language = file.Language,
            SubtitleForPath = file.SubtitleForPath
        };
    }

    public static LibraryFileDto ToDto(this LibraryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return new LibraryFileDto
        {
            FileIndex = file.FileIndex,
            StrmPath = file.StrmPath,
            NfoPath = file.NfoPath,
            SidecarPaths = [.. file.SidecarPaths]
        };
    }

    public static StreamSessionDto ToDto(this StreamSessionInfo session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return new StreamSessionDto
        {
            EntryId = session.EntryId,
            FileIndex = session.FileIndex,
            Readers = session.Readers,
            LastAccessUtc = session.LastAccessUtc,
            Length = session.Length
        };
    }

    public static MagnetifyEngineDto ToDto(this EngineStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        return new MagnetifyEngineDto
        {
            Running = status.Running,
            Torrents = status.Torrents,
            OpenStreamEntries = status.OpenStreamEntries,
            StreamReaders = status.StreamReaders,
            DownloadRate = status.DownloadRate,
            UploadRate = status.UploadRate
        };
    }
}
