namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// The admin's bot. The token and the server it was checked with are one thing, so that a token can never be sent to another server.
/// </summary>
/// <param name="Token">The token: a secret.</param>
/// <param name="Server">The address of the Bot API: Telegram's, unless the admin runs their own.</param>
/// <param name="Name">The name, without the @.</param>
public sealed record TelegramBot(string Token, string Server, string Name)
{
    /// <summary>The address of Telegram's own server.</summary>
    public const string DefaultServer = "https://api.telegram.org";

    /// <summary>Never shows the token, wherever this ends up.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => "@" + Name;
}
