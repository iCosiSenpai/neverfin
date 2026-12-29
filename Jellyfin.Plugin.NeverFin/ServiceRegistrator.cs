using Jellyfin.Data.Events.Users;
using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Jellyfin.Plugin.NeverFin.Watching;
using Jellyfin.Plugin.NeverFin.Web;
using Jellyfin.Plugin.NeverFin.Writing;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin;

/// <summary>
/// Adds the plugin's services to the server.
/// </summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    private static readonly Func<string> _language = () => Plugin.Instance!.Configuration.Language;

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
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<Recognition>(p, TimeProvider.System));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<StoryResolver>(p, TimeProvider.System));
        serviceCollection.AddSingleton<TelegramClient>();
        serviceCollection.AddSingleton<ChannelHttp>();
        serviceCollection.AddSingleton<IChannel, TelegramChannel>();
        serviceCollection.AddSingleton<IChannel, NtfyChannel>();
        serviceCollection.AddSingleton<IChannel, DiscordChannel>();
        serviceCollection.AddSingleton<IChannel, EmailChannel>();
        serviceCollection.AddSingleton<IChannel, GotifyChannel>();
        serviceCollection.AddSingleton<IChannel, PushoverChannel>();
        serviceCollection.AddSingleton<IChannel, MatrixChannel>();
        serviceCollection.AddSingleton<IChannel, SlackChannel>();
        serviceCollection.AddSingleton<IChannel, AppriseChannel>();
        serviceCollection.AddSingleton<IChannel, WebhookChannel>();
        serviceCollection.AddSingleton<ChannelList>();
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<TelegramLinker>(p, TimeProvider.System));
        serviceCollection.AddSingleton(_ => new AiClient(new ChannelHttp(TimeSpan.FromMinutes(5), AiClient.MaxAnswer)));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<Narrator>(p, Path.Combine(Folder(p), "cache"), TimeProvider.System));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<Courier>(p, _language, TimeProvider.System));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<Connector>(p, _language, TimeProvider.System));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<NewsRound>(p, TimeProvider.System));
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<Shelf>(p, TimeProvider.System));
        serviceCollection.AddSingleton<Showcase>();
        serviceCollection.AddSingleton(_ => new Crowd(TimeProvider.System));
        serviceCollection.AddSingleton<PersonServices>();
        serviceCollection.AddSingleton<WebScreens>();
        serviceCollection.AddHostedService<WebClient>();
        serviceCollection.AddSingleton(p => ActivatorUtilities.CreateInstance<SeasonNotes>(p, () => Plugin.Instance!.Configuration.SeasonNotes, _language, TimeProvider.System));
        serviceCollection.AddSingleton<SeasonNotesFilter>();
        serviceCollection.Configure<MvcOptions>(o => o.Filters.AddService<SeasonNotesFilter>());
        serviceCollection.AddScoped<IEventConsumer<UserDeletedEventArgs>, DeletedUsers>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<Courier>());
        serviceCollection.AddHostedService<TelegramListener>();
        serviceCollection.AddHostedService(p => ActivatorUtilities.CreateInstance<Watcher>(p, TimeProvider.System));
    }

    private static string Folder(IServiceProvider provider) => Path.Combine(provider.GetRequiredService<IApplicationPaths>().DataPath, "neverfin");
}
