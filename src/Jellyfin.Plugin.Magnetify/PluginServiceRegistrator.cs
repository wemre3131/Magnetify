using Jellyfin.Plugin.Magnetify.Core;
using Jellyfin.Plugin.Magnetify.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Magnetify;

/// <summary>
/// Registers Magnetify's long-lived services and scheduled tasks.
/// </summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<MagnetStore>();
        serviceCollection.AddSingleton<MagnetEngine>();
        serviceCollection.AddSingleton<StreamSessionRegistry>();
        serviceCollection.AddSingleton<LibraryWriter>();
        serviceCollection.AddSingleton<EntrySyncService>();
        serviceCollection.AddSingleton<CacheEvictionService>();
        serviceCollection.AddSingleton<IScheduledTask, SyncScheduledTask>();
        serviceCollection.AddSingleton<IScheduledTask, CacheScheduledTask>();
    }
}
