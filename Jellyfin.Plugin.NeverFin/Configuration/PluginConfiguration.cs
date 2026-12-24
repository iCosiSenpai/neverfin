using Jellyfin.Plugin.NeverFin.Telegram;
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
    /// Gets or sets the address of Telegram's Bot API, for those who run their own.
    /// </summary>
    public string TelegramServer { get; set; } = TelegramClient.DefaultServer;

    /// <summary>
    /// Gets or sets the name of the Telegram bot, without the @. Its token is a secret and is kept elsewhere.
    /// </summary>
    public string TelegramBot { get; set; } = string.Empty;
}
