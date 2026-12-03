using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Magnetify.Models;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// A file discovered in torrent metadata, independent of MonoTorrent types so the
/// classifier can be unit tested.
/// </summary>
/// <param name="Index">The torrent file index.</param>
/// <param name="Path">The path relative to the torrent root.</param>
/// <param name="Length">The file size in bytes.</param>
public sealed record TorrentFileInfo(int Index, string Path, long Length);

/// <summary>
/// The result of classifying a torrent's files.
/// </summary>
/// <param name="Kind">Whether the torrent became a movie or a series.</param>
/// <param name="SeriesName">The resolved series name.</param>
/// <param name="MovieTitle">The resolved movie title.</param>
/// <param name="Year">The resolved release year.</param>
/// <param name="Files">The classified file descriptors.</param>
/// <param name="TotalSize">The total torrent size in bytes.</param>
public sealed record ClassificationResult(
    EntryKind Kind,
    string? SeriesName,
    string? MovieTitle,
    int? Year,
    IReadOnlyList<MagnetEntryFile> Files,
    long TotalSize);

/// <summary>
/// Turns a flat torrent file list into Jellyfin-shaped movies and episodes.
/// </summary>
public static class MediaClassifier
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".ts", ".m2ts", ".mts",
        ".mpg", ".mpeg", ".flv", ".ogv", ".rmvb", ".rm", ".divx", ".vob", ".asf", ".3gp"
    };

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub", ".smi", ".sup"
    };

    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "en", ["eng"] = "en", ["english"] = "en",
        ["de"] = "de", ["ger"] = "de", ["deu"] = "de", ["german"] = "de",
        ["es"] = "es", ["spa"] = "es", ["spanish"] = "es",
        ["fr"] = "fr", ["fre"] = "fr", ["fra"] = "fr", ["french"] = "fr",
        ["it"] = "it", ["ita"] = "it", ["italian"] = "it",
        ["pt"] = "pt", ["por"] = "pt", ["portuguese"] = "pt",
        ["ru"] = "ru", ["rus"] = "ru", ["russian"] = "ru",
        ["ja"] = "ja", ["jpn"] = "ja", ["japanese"] = "ja",
        ["ko"] = "ko", ["kor"] = "ko", ["korean"] = "ko",
        ["zh"] = "zh", ["chi"] = "zh", ["zho"] = "zh", ["chinese"] = "zh",
        ["nl"] = "nl", ["dut"] = "nl", ["nld"] = "nl", ["dutch"] = "nl",
        ["pl"] = "pl", ["pol"] = "pl", ["polish"] = "pl",
        ["tr"] = "tr", ["tur"] = "tr", ["turkish"] = "tr",
        ["ar"] = "ar", ["ara"] = "ar", ["arabic"] = "ar",
        ["hi"] = "hi", ["hin"] = "hi", ["hindi"] = "hi",
        ["sv"] = "sv", ["swe"] = "sv", ["swedish"] = "sv",
        ["no"] = "no", ["nor"] = "no", ["norwegian"] = "no",
        ["da"] = "da", ["dan"] = "da", ["danish"] = "da",
        ["fi"] = "fi", ["fin"] = "fi", ["finnish"] = "fi",
        ["cs"] = "cs", ["cze"] = "cs", ["ces"] = "cs", ["czech"] = "cs",
        ["hu"] = "hu", ["hun"] = "hu", ["hungarian"] = "hu",
        ["el"] = "el", ["gre"] = "el", ["ell"] = "el", ["greek"] = "el",
        ["he"] = "he", ["heb"] = "he", ["hebrew"] = "he",
        ["uk"] = "uk", ["ukr"] = "uk", ["ukrainian"] = "uk",
        ["ro"] = "ro", ["rum"] = "ro", ["ron"] = "ro", ["romanian"] = "ro",
        ["id"] = "id", ["ind"] = "id", ["indonesian"] = "id",
        ["vi"] = "vi", ["vie"] = "vi", ["vietnamese"] = "vi",
        ["th"] = "th", ["tha"] = "th", ["thai"] = "th"
    };

    private static readonly Regex SeasonFolderRegex = new(
        @"(?:^|[\\/])season[\s._-]*(?<season>\d{1,2})(?:[\\/]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex LanguageSuffixRegex = new(
        @"[._\-\s](?<lang>[A-Za-z]{2,12})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SampleRegex = new(
        @"(?<![A-Za-z0-9])sample(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Classifies a resolved torrent.
    /// </summary>
    /// <param name="torrentName">The name reported by the torrent metadata.</param>
    /// <param name="files">The files contained in the torrent.</param>
    /// <param name="requestedKind">The user's requested presentation.</param>
    /// <param name="displayName">An optional title override.</param>
    /// <param name="seriesNameOverride">An optional series name override.</param>
    /// <param name="seasonOverride">An optional season number for absolute-numbered releases.</param>
    /// <returns>The classification result.</returns>
    public static ClassificationResult Classify(
        string torrentName,
        IReadOnlyList<TorrentFileInfo> files,
        EntryKind requestedKind = EntryKind.Auto,
        string? displayName = null,
        string? seriesNameOverride = null,
        int? seasonOverride = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        var totalSize = files.Sum(f => f.Length);
        var videos = new List<(TorrentFileInfo File, ParsedRelease Parsed)>();
        var subtitles = new List<TorrentFileInfo>();

        foreach (var file in files)
        {
            var extension = GetExtension(file.Path);
            if (VideoExtensions.Contains(extension))
            {
                videos.Add((file, ReleaseNameParser.Parse(file.Path, seasonOverride)));
            }
            else if (SubtitleExtensions.Contains(extension))
            {
                subtitles.Add(file);
            }
        }

        if (videos.Count == 0)
        {
            return new ClassificationResult(
                requestedKind == EntryKind.Series ? EntryKind.Series : EntryKind.Movie,
                seriesNameOverride,
                displayName ?? ReleaseNameParser.CleanTitle(torrentName),
                ReleaseNameParser.ParseYear(torrentName),
                [],
                totalSize);
        }

        var episodeCount = videos.Count(v => v.Parsed.IsEpisode);
        var treatAsSeries = requestedKind switch
        {
            EntryKind.Series => true,
            EntryKind.Movie => false,
            _ => episodeCount > 0 || LooksLikeSeasonPack(torrentName, files)
        };

        var result = treatAsSeries
            ? ClassifySeries(torrentName, videos, subtitles, files, displayName, seriesNameOverride, seasonOverride)
            : ClassifyMovie(torrentName, videos, subtitles, displayName);

        result = result with { TotalSize = totalSize };
        return result;
    }

    private static ClassificationResult ClassifySeries(
        string torrentName,
        List<(TorrentFileInfo File, ParsedRelease Parsed)> videos,
        List<TorrentFileInfo> subtitles,
        IReadOnlyList<TorrentFileInfo> allFiles,
        string? displayName,
        string? seriesNameOverride,
        int? seasonOverride)
    {
        var parsedEpisodes = videos.Where(v => v.Parsed.IsEpisode).ToList();
        var hasParsedEpisodes = parsedEpisodes.Count > 0;

        var seriesName = seriesNameOverride;
        if (string.IsNullOrWhiteSpace(seriesName))
        {
            seriesName = MostCommonTitle(parsedEpisodes.Select(v => v.Parsed.Title));
        }

        if (string.IsNullOrWhiteSpace(seriesName))
        {
            seriesName = ReleaseNameParser.CleanTitle(torrentName);
        }

        if (string.IsNullOrWhiteSpace(seriesName))
        {
            seriesName = displayName ?? "Magnetify Series";
        }

        var year = parsedEpisodes.Select(v => v.Parsed.Year).FirstOrDefault(y => y is not null)
            ?? ReleaseNameParser.ParseYear(torrentName);

        var ordered = videos
            .OrderBy(v => v.Parsed.Season ?? seasonOverride ?? ParseSeasonFromPath(v.File.Path) ?? 1)
            .ThenBy(v => v.Parsed.Episode ?? int.MaxValue)
            .ThenBy(v => v.File.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var classified = new List<MagnetEntryFile>(ordered.Count);
        var sequence = 1;

        foreach (var video in ordered)
        {
            var season = video.Parsed.Season
                ?? seasonOverride
                ?? ParseSeasonFromPath(video.File.Path)
                ?? 1;

            int? episode = video.Parsed.Episode;
            if (episode is null && !hasParsedEpisodes)
            {
                episode = sequence;
            }

            sequence++;

            var isSample = SampleRegex.IsMatch(video.File.Path);
            if (episode is null)
            {
                classified.Add(CreateFile(video.File, EntryFileRole.Extra));
                continue;
            }

            classified.Add(new MagnetEntryFile
            {
                Index = video.File.Index,
                Path = video.File.Path,
                Length = video.File.Length,
                Role = isSample ? EntryFileRole.Extra : EntryFileRole.Video,
                Season = season,
                Episode = episode,
                EndEpisode = video.Parsed.EndEpisode,
                Title = video.Parsed.EpisodeTitle ?? $"Episode {episode.Value.ToString(CultureInfo.InvariantCulture)}"
            });
        }

        AssociateSubtitles(classified, subtitles, allFiles);

        return new ClassificationResult(
            EntryKind.Series,
            seriesName,
            null,
            year,
            classified.OrderBy(f => f.Season).ThenBy(f => f.Episode).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            0);
    }

    private static ClassificationResult ClassifyMovie(
        string torrentName,
        List<(TorrentFileInfo File, ParsedRelease Parsed)> videos,
        List<TorrentFileInfo> subtitles,
        string? displayName)
    {
        var largest = videos.OrderByDescending(v => v.File.Length).First();
        var title = displayName;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = largest.Parsed.Title;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = ReleaseNameParser.CleanTitle(torrentName);
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Magnetify Movie";
        }

        var year = largest.Parsed.Year ?? ReleaseNameParser.ParseYear(torrentName);
        var parts = videos
            .Select(v => (v.File, Part: ReleaseNameParser.ParseMultiPart(ReleaseNameParser.GetFileName(v.File.Path))))
            .Where(v => v.Part is not null)
            .ToList();

        var keepParts = parts.Count >= 2;
        var classified = new List<MagnetEntryFile>();

        foreach (var video in videos)
        {
            var part = ReleaseNameParser.ParseMultiPart(ReleaseNameParser.GetFileName(video.File.Path));
            var isPrimary = video.File.Index == largest.File.Index;
            var role = isPrimary || (keepParts && part is not null)
                ? EntryFileRole.Video
                : EntryFileRole.Extra;

            if (SampleRegex.IsMatch(video.File.Path))
            {
                role = EntryFileRole.Extra;
            }

            classified.Add(new MagnetEntryFile
            {
                Index = video.File.Index,
                Path = video.File.Path,
                Length = video.File.Length,
                Role = role,
                Title = title,
                Part = role == EntryFileRole.Video ? part : null
            });
        }

        AssociateSubtitles(classified, subtitles, videos.Select(v => v.File).ToList());

        return new ClassificationResult(
            EntryKind.Movie,
            null,
            title,
            year,
            classified.OrderBy(f => f.Part ?? 0).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            0);
    }

    private static void AssociateSubtitles(
        List<MagnetEntryFile> classified,
        List<TorrentFileInfo> subtitles,
        IReadOnlyList<TorrentFileInfo> videos)
    {
        var videoKeys = classified
            .Where(f => f.Role == EntryFileRole.Video)
            .ToDictionary(f => BaseKey(f.Path), f => f.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var subtitle in subtitles)
        {
            var subtitleName = ReleaseNameParser.GetFileName(subtitle.Path);
            var language = DetectLanguage(subtitleName);
            var key = BaseKey(subtitle.Path);
            string? target = null;

            if (videoKeys.TryGetValue(key, out var exact))
            {
                target = exact;
            }
            else if (videoKeys.Count == 1)
            {
                target = videoKeys.Values.First();
            }
            else
            {
                var candidate = videoKeys.Keys.FirstOrDefault(k => key.StartsWith(k, StringComparison.OrdinalIgnoreCase));
                if (candidate is not null)
                {
                    target = videoKeys[candidate];
                }
            }

            if (target is null)
            {
                continue;
            }

            classified.Add(new MagnetEntryFile
            {
                Index = subtitle.Index,
                Path = subtitle.Path,
                Length = subtitle.Length,
                Role = EntryFileRole.Subtitle,
                Language = language,
                SubtitleForPath = target
            });
        }
    }

    private static MagnetEntryFile CreateFile(TorrentFileInfo file, EntryFileRole role)
        => new()
        {
            Index = file.Index,
            Path = file.Path,
            Length = file.Length,
            Role = role
        };

    private static string BaseKey(string path)
    {
        var fileName = ReleaseNameParser.GetFileName(path);
        var extension = GetExtension(fileName);
        var withoutExtension = extension.Length > 0 ? fileName[..^extension.Length] : fileName;

        var languageMatch = LanguageSuffixRegex.Match(withoutExtension);
        if (languageMatch.Success && LanguageAliases.ContainsKey(languageMatch.Groups["lang"].Value))
        {
            withoutExtension = withoutExtension[..languageMatch.Index];
        }

        var directory = ReleaseNameParser.GetDirectoryName(path) ?? string.Empty;
        return (directory + "/" + withoutExtension).ToLowerInvariant();
    }

    private static string? DetectLanguage(string fileName)
    {
        var extension = GetExtension(fileName);
        var withoutExtension = extension.Length > 0 ? fileName[..^extension.Length] : fileName;
        var match = LanguageSuffixRegex.Match(withoutExtension);
        if (!match.Success)
        {
            return null;
        }

        return LanguageAliases.TryGetValue(match.Groups["lang"].Value, out var language) ? language : null;
    }

    private static int? ParseSeasonFromPath(string path)
    {
        var match = SeasonFolderRegex.Match(path);
        return match.Success
            ? int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture)
            : null;
    }

    private static bool LooksLikeSeasonPack(string torrentName, IReadOnlyList<TorrentFileInfo> files)
    {
        if (SeasonFolderRegex.IsMatch(torrentName))
        {
            return true;
        }

        return files.Any(f => SeasonFolderRegex.IsMatch(f.Path));
    }

    private static string? MostCommonTitle(IEnumerable<string> titles)
    {
        return titles
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.Length)
            .Select(g => g.Key)
            .FirstOrDefault();
    }

    private static string GetExtension(string path)
    {
        var fileName = ReleaseNameParser.GetFileName(path);
        var index = fileName.LastIndexOf('.');
        return index >= 0 ? fileName[index..] : string.Empty;
    }
}
