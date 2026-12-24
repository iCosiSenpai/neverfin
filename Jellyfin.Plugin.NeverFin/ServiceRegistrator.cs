using Jellyfin.Data.Events.Users;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Jellyfin.Plugin.NeverFin.Watching;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin;

/// <summary>
/// Adds the plugin's services to the server.
/// </summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<Localizer>();
        serviceCollection.AddSingleton<MessageWriter>();
        serviceCollection.AddSingleton<ILibrary, JellyfinLibrary>();
        serviceCollection.AddSingleton(p => new Store(Folder(p), p.GetRequiredService<ILogger<Store>>()));
        serviceCollection.AddSingleton(p => new SourceClient(
            p.GetRequiredService<IHttpClientFactory>(),
            Path.Combine(Folder(p), "cache"),
            TimeProvider.System,
            p.GetRequiredService<ILogger<SourceClient>>()));
        serviceCollection.AddSingleton<AnimeSources>();
        serviceCollection.AddSingleton<StoryResolver>();
        serviceCollection.AddSingleton<TelegramClient>();
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<TelegramLinker>(p, TimeProvider.System));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<Courier>(p, () => Plugin.Instance!.Configuration.Language, TimeProvider.System));
        serviceCollection.AddScoped<IEventConsumer<UserDeletedEventArgs>, DeletedUsers>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<Courier>());
        serviceCollection.AddHostedService(p => ActivatorUtilities.CreateInstance<Watcher>(p, TimeProvider.System));
    }

    private static string Folder(IServiceProvider provider) => Path.Combine(provider.GetRequiredService<IApplicationPaths>().DataPath, "neverfin");
}
