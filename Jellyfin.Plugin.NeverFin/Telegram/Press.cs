using System.Globalization;
using Jellyfin.Plugin.NeverFin.Storage;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// What a button says to the bot. It names how things have to be, not "the opposite of now": Telegram may deliver the
/// same press twice, and people press twice when the network is slow.
/// </summary>
/// <param name="Mark">What the person says, as <see cref="Series"/> calls it.</param>
/// <param name="IsOn">Whether it is true from now on.</param>
/// <param name="Anime">The anime on AniList.</param>
/// <param name="UserId">The Jellyfin user. Anybody can write a number here, so it is believed only from their own chat.</param>
public sealed record Press(string Mark, bool IsOn, int Anime, Guid UserId)
{
    private static readonly string[] _marks = [Series.Follow, Series.Read, Series.Skip];

    /// <summary>
    /// Reads what a button said.
    /// </summary>
    /// <param name="data">The text.</param>
    /// <returns>The press, or null when it is something else.</returns>
    public static Press? Read(string? data)
        => data?.Split(':') is [var mark, var isOn, var anime, var user]
            && _marks.Contains(mark)
            && (isOn is "0" or "1")
            && int.TryParse(anime, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && Guid.TryParseExact(user, "N", out var userId)
            ? new Press(mark, isOn == "1", id, userId)
            : null;

    /// <summary>Writes it, in less than the 64 bytes Telegram allows.</summary>
    /// <returns>The text.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Mark}:{(IsOn ? 1 : 0)}:{Anime}:{UserId:N}");
}
