using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Result of parsing a release or episode file name.
/// </summary>
/// <param name="Title">The cleaned series or movie title.</param>
/// <param name="Season">The season number, when the name contains one.</param>
/// <param name="Episode">The episode number, when the name contains one.</param>
/// <param name="EndEpisode">The final episode of a multi-episode file.</param>
/// <param name="EpisodeTitle">The cleaned episode title, when the name contains one.</param>
/// <param name="Year">The release year, when the name contains one.</param>
/// <param name="IsEpisode">Whether the name looked like an episode.</param>
public sealed record ParsedRelease(
    string Title,
    int? Season,
    int? Episode,
    int? EndEpisode,
    string? EpisodeTitle,
    int? Year,
    bool IsEpisode);

/// <summary>
/// Pulls titles, seasons and episode numbers out of release names such as
/// <c>[SubsPlease] Sousou no Frieren - 12 (1080p) [ABCD1234].mkv</c> or
/// <c>Show.Name.S02E05.1080p.WEB-DL.mkv</c>.
/// </summary>
public static class ReleaseNameParser
{
    private static readonly Regex ExtensionRegex = new(
        @"\.[A-Za-z0-9]{2,5}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SeasonEpisodeRegex = new(
        @"(?<![A-Za-z0-9])s(?<season>\d{1,2})[\s._-]*e(?<episode>\d{1,3})(?:[\s._-]*(?:e|-e|\+e)[\s._-]*(?<end>\d{1,3}))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CrossRegex = new(
        @"(?<![A-Za-z0-9])(?<season>\d{1,2})x(?<episode>\d{2,3})(?!\d)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SeasonWordRegex = new(
        @"(?<![A-Za-z0-9])season[\s._-]*(?<season>\d{1,2})(?!\d)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AnimeAbsoluteRegex = new(
        @"\s+-\s+(?<episode>\d{1,4})(?:v\d+)?(?=\s|$|\[|\()",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YearRegex = new(
        @"(?:^|[^0-9])(?<year>(?:19|20)\d{2})(?:[^0-9]|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BracketGroupRegex = new(
        @"[\[{][^\]}]*[\]}]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex YearParenthesesRegex = new(
        @"\((?<year>(?:19|20)\d{2})\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ParenthesesRegex = new(
        @"\([^)]*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ReleaseTagRegex = new(
        @"(?<![A-Za-z0-9])(?:"
        + @"2160p|1440p|1080p|720p|576p|480p|360p|"
        + @"uhd|hdrip|bdrip|brrip|bluray|blu-ray|bdremux|remux|web-?dl|web-?rip|webrip|hdtv|dvdrip|dvd|"
        + @"x264|x265|h\.?264|h\.?265|hevc|avc|xvid|divx|av1|vp9|"
        + @"aac|ac3|eac3|dts(?:-hd)?|truehd|atmos|flac|opus|mp3|ddp?5[\s._-]?1|ddp?7[\s._-]?1|5[\s._-]?1|7[\s._-]?1|"
        + @"10bit|8bit|hdr10\+?|hdr|dolby[\s._-]?vision|dv|"
        + @"proper|repack|extended|uncut|unrated|remastered|internal|limited|"
        + @"multi|dual[\s._-]?audio|subbed|dubbed|eng[\s._-]?sub|"
        + @"complete|batch|season[\s._-]?\d{1,2}|"
        + @"yify|yts|rarbg|eztv|ettv|tgx|ion10|ntb|flux|kogi|successfulcrab"
        + @")(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MultiPartRegex = new(
        @"(?<![A-Za-z0-9])(?:cd|part|disc|disk)[\s._-]*(?<part>\d{1,2})(?![0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PureEpisodeRegex = new(
        @"^(?:episode[\s._-]*)?(?<episode>\d{1,4})(?:v\d+)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex LeadingBracketsRegex = new(
        @"^\s*(?:\[[^\]]*\]\s*)+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SeparatorRegex = new(
        @"[\s._-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingJunkRegex = new(
        @"[\s._-]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Parses a single file path (relative paths inside a torrent are fine).
    /// </summary>
    /// <param name="path">The path or release name to parse.</param>
    /// <param name="seasonHint">A season number to use for absolute-numbered anime.</param>
    /// <returns>The parsed release information.</returns>
    public static ParsedRelease Parse(string path, int? seasonHint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fileName = GetFileName(path);
        var withoutExtension = ExtensionRegex.Replace(fileName, string.Empty);
        var displayName = StripLeadingBrackets(withoutExtension);
        var year = ParseYear(displayName);

        var match = SeasonEpisodeRegex.Match(displayName);
        if (match.Success)
        {
            var season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
            var episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
            var end = match.Groups["end"].Success
                ? int.Parse(match.Groups["end"].Value, CultureInfo.InvariantCulture)
                : (int?)null;

            return new ParsedRelease(
                CleanTitle(displayName[..match.Index]),
                season,
                episode,
                end,
                CleanEpisodeTitle(displayName[(match.Index + match.Length)..]),
                year,
                true);
        }

        match = CrossRegex.Match(displayName);
        if (match.Success)
        {
            var season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
            var episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);

            return new ParsedRelease(
                CleanTitle(displayName[..match.Index]),
                season,
                episode,
                null,
                CleanEpisodeTitle(displayName[(match.Index + match.Length)..]),
                year,
                true);
        }

        match = SeasonWordRegex.Match(displayName);
        if (match.Success)
        {
            var season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
            var remainder = displayName[(match.Index + match.Length)..];
            var episodeMatch = PureEpisodeRegex.Match(CleanEpisodeTitle(remainder) ?? string.Empty);
            var episode = episodeMatch.Success
                ? int.Parse(episodeMatch.Groups["episode"].Value, CultureInfo.InvariantCulture)
                : (int?)null;

            return new ParsedRelease(
                CleanTitle(displayName[..match.Index]),
                season,
                episode,
                null,
                episode is null ? null : $"Episode {episode}",
                year,
                episode is not null);
        }

        match = AnimeAbsoluteRegex.Match(displayName);
        if (match.Success)
        {
            var episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
            if (episode is > 0 and < 2000)
            {
                return new ParsedRelease(
                    CleanTitle(displayName[..match.Index]),
                    seasonHint ?? 1,
                    episode,
                    null,
                    CleanEpisodeTitle(displayName[(match.Index + match.Length)..]),
                    year,
                    true);
            }
        }

        match = PureEpisodeRegex.Match(CleanTitle(displayName));
        if (match.Success)
        {
            var episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
            return new ParsedRelease(
                CleanTitle(GetDirectoryName(path) ?? string.Empty),
                seasonHint ?? 1,
                episode,
                null,
                $"Episode {episode}",
                year,
                true);
        }

        return new ParsedRelease(CleanTitle(displayName), null, null, null, null, year, false);
    }

    /// <summary>
    /// Cleans a release title: removes bracket groups, release tags and separators.
    /// </summary>
    /// <param name="value">The raw value.</param>
    /// <returns>A display-ready title.</returns>
    public static string CleanTitle(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var working = ExtensionRegex.Replace(value, string.Empty);
        working = BracketGroupRegex.Replace(working, " ");
        working = YearParenthesesRegex.Replace(working, " ${year} ");
        working = ParenthesesRegex.Replace(working, " ");
        working = working.Replace('_', ' ').Replace('.', ' ');
        working = ReleaseTagRegex.Replace(working, " ");
        working = SeparatorRegex.Replace(working, " ");
        working = TrailingJunkRegex.Replace(working, string.Empty);
        return working.Trim();
    }

    /// <summary>
    /// Parses the release year out of a name.
    /// </summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The year, if one was found.</returns>
    public static int? ParseYear(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var match = YearRegex.Match(value.Replace('_', ' ').Replace('.', ' '));
        if (match.Success && int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            return year;
        }

        return null;
    }

    /// <summary>
    /// Detects a multi-part movie marker such as <c>cd1</c>, <c>part 2</c> or <c>disc3</c>.
    /// </summary>
    /// <param name="value">The raw file name.</param>
    /// <returns>The part number, if any.</returns>
    public static int? ParseMultiPart(string value)
    {
        var match = MultiPartRegex.Match(value);
        return match.Success && int.TryParse(match.Groups["part"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var part)
            ? part
            : null;
    }

    /// <summary>
    /// Gets the final path segment of a torrent path, supporting both separators.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The file name.</returns>
    public static string GetFileName(string path)
    {
        var index = path.LastIndexOfAny(['/', '\\']);
        return index >= 0 ? path[(index + 1)..] : path;
    }

    /// <summary>
    /// Gets the directory portion of a torrent path, supporting both separators.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The directory, or <see langword="null"/> when the path has none.</returns>
    public static string? GetDirectoryName(string path)
    {
        var index = path.LastIndexOfAny(['/', '\\']);
        return index > 0 ? path[..index] : null;
    }

    private static string StripLeadingBrackets(string value)
    {
        var stripped = LeadingBracketsRegex.Replace(value, string.Empty);
        return string.IsNullOrWhiteSpace(stripped) ? value : stripped;
    }

    private static string? CleanEpisodeTitle(string value)
    {
        var cleaned = CleanTitle(value);
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }
}
