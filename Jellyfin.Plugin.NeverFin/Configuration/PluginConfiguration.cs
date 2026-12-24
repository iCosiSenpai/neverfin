using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.NeverFin.Configuration;

/// <summary>
/// Settings that are safe to show. Jellyfin sends this object to the admin's browser as it is, so
/// keys and tokens must never be added here.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the language of the messages: "auto" follows the server, otherwise a code such as "it".
    /// </summary>
    public string Language { get; set; } = "auto";
}
