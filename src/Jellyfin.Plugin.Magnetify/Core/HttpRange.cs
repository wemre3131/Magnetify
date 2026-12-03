using System.Globalization;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// An inclusive byte range.
/// </summary>
/// <param name="Start">The first byte.</param>
/// <param name="End">The last byte.</param>
public readonly record struct ByteRange(long Start, long End)
{
    /// <summary>
    /// Gets the number of bytes in the range.
    /// </summary>
    public long Length => End >= Start ? End - Start + 1 : 0;
}

/// <summary>
/// The range selected for one HTTP response.
/// </summary>
/// <param name="Range">The byte range.</param>
/// <param name="IsPartial">Whether the client asked for a range.</param>
public sealed record RangeSelection(ByteRange Range, bool IsPartial);

/// <summary>
/// Parses HTTP <c>Range</c> headers for the plugin's stream endpoint. Only a
/// single range is supported because video players always request one; extra
/// ranges are ignored.
/// </summary>
public static class HttpRange
{
    /// <summary>
    /// Parses a <c>Range</c> header.
    /// </summary>
    /// <param name="header">The raw header value, or <see langword="null"/>.</param>
    /// <param name="contentLength">The total entity length.</param>
    /// <returns>
    /// The selected range, or <see langword="null"/> when the header is malformed
    /// or unsatisfiable.
    /// </returns>
    public static RangeSelection? Parse(string? header, long contentLength)
    {
        if (contentLength < 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(header))
        {
            return new RangeSelection(new ByteRange(0, contentLength - 1), false);
        }

        var equals = header.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0 || !header[..equals].Trim().Equals("bytes", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var spec = header[(equals + 1)..].Trim();
        var comma = spec.IndexOf(',', StringComparison.Ordinal);
        if (comma >= 0)
        {
            spec = spec[..comma].Trim();
        }

        if (spec.Length == 0)
        {
            return null;
        }

        var dash = spec.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
        {
            return null;
        }

        var startText = spec[..dash].Trim();
        var endText = spec[(dash + 1)..].Trim();

        if (startText.Length == 0)
        {
            if (!TryParsePositive(endText, out var suffixLength) || suffixLength <= 0 || contentLength == 0)
            {
                return null;
            }

            var start = Math.Max(0, contentLength - suffixLength);
            return new RangeSelection(new ByteRange(start, contentLength - 1), true);
        }

        if (!TryParseNonNegative(startText, out var rangeStart) || rangeStart < 0)
        {
            return null;
        }

        if (contentLength == 0)
        {
            return rangeStart == 0
                ? new RangeSelection(new ByteRange(0, -1), true)
                : null;
        }

        if (rangeStart >= contentLength)
        {
            return null;
        }

        long rangeEnd;
        if (endText.Length == 0)
        {
            rangeEnd = contentLength - 1;
        }
        else if (!TryParseNonNegative(endText, out rangeEnd) || rangeEnd < rangeStart)
        {
            return null;
        }

        rangeEnd = Math.Min(rangeEnd, contentLength - 1);
        return new RangeSelection(new ByteRange(rangeStart, rangeEnd), true);
    }

    private static bool TryParseNonNegative(string value, out long result)
        => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= 0;

    private static bool TryParsePositive(string value, out long result)
        => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result > 0;
}
