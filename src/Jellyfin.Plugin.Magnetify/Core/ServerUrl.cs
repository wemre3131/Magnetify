using Jellyfin.Plugin.Magnetify.Configuration;
using MediaBrowser.Controller;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Resolves the base URL that is written into generated <c>.strm</c> files.
/// </summary>
public static class ServerUrl
{
    /// <summary>
    /// Gets the URL that Jellyfin clients should use to reach this server.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="applicationHost">The server application host used as a fallback.</param>
    /// <returns>A base URL without a trailing slash.</returns>
    public static string GetBaseUrl(PluginConfiguration configuration, IServerApplicationHost applicationHost)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(applicationHost);

        var configured = configuration.PublicBaseUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.TrimEnd('/');
        }

        var scheme = applicationHost.ListenWithHttps ? "https" : "http";
        var port = applicationHost.ListenWithHttps ? applicationHost.HttpsPort : applicationHost.HttpPort;
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{scheme}://127.0.0.1:{port}");
    }

    /// <summary>
    /// Builds the anonymous stream URL for one file.
    /// </summary>
    /// <param name="baseUrl">The server base URL.</param>
    /// <param name="streamToken">The entry's secret stream token.</param>
    /// <param name="fileIndex">The torrent file index.</param>
    /// <returns>The absolute stream URL.</returns>
    public static string GetStreamUrl(string baseUrl, string streamToken, int fileIndex)
        => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{baseUrl.TrimEnd('/')}/Magnetify/Stream/{Uri.EscapeDataString(streamToken)}/{fileIndex}");
}
