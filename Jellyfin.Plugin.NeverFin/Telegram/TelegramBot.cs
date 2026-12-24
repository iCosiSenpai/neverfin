using System.Net;
using System.Net.Sockets;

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

    private static readonly string[] _localNames = [".local", ".lan", ".home", ".internal", ".home.arpa"];

    /// <summary>
    /// Tells whether a token can travel to an address: encrypted, or without leaving the local network.
    /// </summary>
    /// <param name="server">The address.</param>
    /// <returns>True when it can.</returns>
    public static bool IsSafeServer(string server)
        => Uri.TryCreate(server, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && IsLocal(address)));

    /// <summary>Never shows the token, wherever this ends up.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => "@" + Name;

    private static bool IsLocal(Uri address)
    {
        var host = address.DnsSafeHost;
        if (!IPAddress.TryParse(host, out var ip))
        {
            return address.IsLoopback || !host.Contains('.', StringComparison.Ordinal) || _localNames.Any(n => host.EndsWith(n, StringComparison.OrdinalIgnoreCase));
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return IPAddress.IsLoopback(ip) || ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal;
        }

        return ip.GetAddressBytes() is [10 or 127, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..] or [100, >= 64 and <= 127, ..];
    }
}
