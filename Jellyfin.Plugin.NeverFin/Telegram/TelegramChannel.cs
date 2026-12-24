using System.Globalization;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// Telegram, through a bot of the admin.
/// </summary>
/// <param name="telegram">The Bot API.</param>
public sealed class TelegramChannel(TelegramClient telegram) : IChannel
{
    /// <summary>The ID of the channel.</summary>
    public const string Key = "telegram";

    /// <inheritdoc />
    public string Id => Key;

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Start;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        new ChannelField("token", "password") { MovesPeople = true },
        new ChannelField("server", "url", Default: TelegramBot.DefaultServer, IsAdvanced: true),
        new ChannelField("buttons", "select", Default: "on", IsAdvanced: true) { Options = ["on", "off"] },
    ];

    /// <inheritdoc />
    public ChannelField? PersonField => null;

    /// <summary>
    /// Gets the bot from the settings.
    /// </summary>
    /// <param name="settings">The settings of the channel; null when it is not set up.</param>
    /// <returns>The bot, or null.</returns>
    public static TelegramBot? Bot(ChannelSettings? settings) => settings is null ? null : new TelegramBot(settings["token"], settings["server"], settings.Name);

    /// <inheritdoc />
    /// <remarks>Whoever set the bot up before there were buttons has them.</remarks>
    public bool HasButtons(ChannelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings["buttons"] != "off";
    }

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        var bot = Bot(settings)!;
        if (!TelegramClient.LooksLikeToken(bot.Token))
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a token");
        }

        return settings.Named((await telegram.GetMeAsync(bot, cancellationToken).ConfigureAwait(false)).Username ?? string.Empty);
    }

    /// <inheritdoc />
    public Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
        => throw new NotSupportedException("a chat is opened by the person");

    /// <inheritdoc />
    public Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
        => telegram.SendAsync(Bot(settings)!, long.Parse(address, CultureInfo.InvariantCulture), TelegramFormat.Format(message), TelegramFormat.Buttons(message), cancellationToken);
}
