using Jellyfin.Plugin.NeverFin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.NeverFin;

/// <summary>
/// The plugin's entry point. Background work lives in the services added by <see cref="ServiceRegistrator"/>.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">The server's folders.</param>
    /// <param name="xmlSerializer">The server's XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Gets the running plugin, or null before the server created it.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "NeverFin";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("4397420c-0d99-442c-90c1-6dd636036e5b");

    /// <inheritdoc />
    public override string Description => "Finished an anime season? NeverFin tells you where to continue reading and what to watch next.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        var web = typeof(Plugin).Namespace + ".Web.";
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = web + "neverfin.html",
                EnableInMainMenu = true,
                MenuIcon = "auto_stories",
            },
            new PluginPageInfo { Name = "NeverFinJs", EmbeddedResourcePath = web + "neverfin.js" },
            new PluginPageInfo { Name = "NeverFinCss", EmbeddedResourcePath = web + "neverfin.css" },
        ];
    }
}
