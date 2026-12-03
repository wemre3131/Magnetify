using System.Globalization;
using System.Reflection;
using Jellyfin.Plugin.Magnetify.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Magnetify;

/// <summary>
/// Magnetify turns magnet links into Jellyfin-playable movies and series without
/// keeping a full copy of every torrent on disk.
/// </summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IHasEmbeddedImage
{
    /// <summary>
    /// The stable plugin identifier. Never change this after the first release.
    /// </summary>
    public const string PluginId = "5a5d6eb8-4357-4de5-ab52-e4194d81c7ee";

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        StoragePath = Path.Combine(applicationPaths.DataPath, "Magnetify");
        Directory.CreateDirectory(StoragePath);
    }

    /// <summary>
    /// Gets the active plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Magnetify";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse(PluginId, CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override string Description =>
        "Play movies and anime straight from magnet links in Jellyfin, with on-demand streaming and a bounded disk cache.";

    /// <summary>
    /// Gets the private data folder used for entries, cached torrents and metadata.
    /// This lives under Jellyfin's data folder (not the plugin folder) so plugin
    /// upgrades never delete the user's magnet library.
    /// </summary>
    public string StoragePath { get; }

    /// <summary>
    /// Gets the plugin version from the assembly metadata.
    /// </summary>
    public static string DisplayVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "Magnetify",
                EmbeddedResourcePath = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.Configuration.configPage.html",
                    GetType().Namespace)
            }
        ];
    }

    /// <inheritdoc />
    public string ImageResourceName => "Jellyfin.Plugin.Magnetify.Configuration.thumb.png";
}
