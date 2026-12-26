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

    /// <summary>
    /// Gets or sets a value indicating whether the browser shows the whole message, when File Transformation is there.
    /// </summary>
    public bool WebPopup { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the page of a season says where to continue reading.
    /// </summary>
    public bool SeasonNotes { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether series without an ID are looked for on AniList by their title.
    /// </summary>
    public bool TitleSearch { get; set; } = true;
}
