using System.Globalization;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;

namespace Jellyfin.Plugin.NeverFin.Library;

/// <summary>
/// The real Jellyfin.
/// </summary>
/// <param name="items">The library.</param>
/// <param name="users">The users.</param>
/// <param name="sessions">The sessions.</param>
/// <param name="configuration">The settings of the server.</param>
public sealed class JellyfinLibrary(ILibraryManager items, IUserManager users, ISessionManager sessions, IServerConfigurationManager configuration) : ILibrary
{
    /// <summary>
    /// How long the message stays on screen. Without it, the web app would open a window to close by hand.
    /// </summary>
    private const long ShowFor = 15_000;

    /// <inheritdoc />
    public string Language => configuration.Configuration.UICulture;

    /// <inheritdoc />
    public LibraryMedia? Read(Guid itemId)
    {
        switch (items.GetItemById(itemId))
        {
            case Movie film:
                return new LibraryMedia(film.Id, film.Name, true, new FinishedItem(null, 0, null, Id(film, "Tmdb"), Id(film, "AniList"), null));

            case Episode { ParentIndexNumber: > 0 and { } number, Series: { } series } episode:
                var last = Episodes(series.Id, number).Select(LastNumber).DefaultIfEmpty(0).Max();
                return last == 0 ? null : new LibraryMedia(
                    episode.SeasonId,
                    series.Name,
                    LastNumber(episode) == last,
                    new FinishedItem(number, last, Id(series, "Tvdb"), Id(series, "Tmdb"), Id(series, "AniList"), Id(episode.Season, "AniList")));

            default:
                return null;
        }
    }

    /// <inheritdoc />
    public LibraryUser? GetUser(Guid userId)
        => users.GetUserById(userId) is not { } user ? null : new LibraryUser(
            user.Username,
            user.MaxParentalRatingScore is not null
                || user.GetPreference(PreferenceKind.BlockUnratedItems).Length > 0
                || user.GetPreference(PreferenceKind.BlockedTags).Length > 0
                || user.GetPreference(PreferenceKind.AllowedTags).Length > 0);

    /// <inheritdoc />
    public Presence Find(Guid userId, AnimeIds ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (users.GetUserById(userId) is not { } user)
        {
            return Presence.Absent;
        }

        var found = ids.TmdbMovies is { Count: > 0 } films
            ? films.SelectMany(id => ByIds(BaseItemKind.Movie, null, id)).ToList()
            : [.. ByIds(BaseItemKind.Series, ids.Tvdb, ids.Tmdb).Where(s => HasSeason(s, ids))];
        return found.Count == 0 ? Presence.Absent : found.Any(i => i.IsVisibleStandalone(user)) ? Presence.Visible : Presence.Hidden;
    }

    /// <inheritdoc />
    public async Task<bool> ShowAsync(Guid userId, string sessionId, string title, string text, CancellationToken cancellationToken)
    {
        var session = sessions.Sessions.FirstOrDefault(s => s.Id == sessionId && s.ContainsUser(userId));

        // Jellyfin accepts commands for sessions with no open connection too, and silently loses them.
        if (session is null
            || !session.SupportedCommands.Contains(GeneralCommandType.DisplayMessage)
            || session.SessionControllers?.Any(c => c.IsSessionActive) != true)
        {
            return false;
        }

        // The screen is shared: what is written for one person must be fine for the others too.
        if (session.AdditionalUsers.Select(u => u.UserId).Append(session.UserId).Any(u => u != userId && GetUser(u) is { IsRestricted: true }))
        {
            return false;
        }

        await sessions.SendMessageCommand(string.Empty, sessionId, new MessageCommand { Header = title, Text = text, TimeoutMs = ShowFor }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static int LastNumber(Episode episode) => episode.IndexNumberEnd ?? episode.IndexNumber ?? 0;

    private static int? Id(BaseItem? item, string provider)
        => int.TryParse(item?.GetProviderId(provider), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    private bool HasSeason(BaseItem series, AnimeIds ids)
    {
        var isTvdb = Id(series, "Tvdb") == ids.Tvdb && ids.TvdbSeason is not null;
        var (season, offset) = isTvdb ? (ids.TvdbSeason, ids.TvdbOffset) : (ids.TmdbSeason, ids.TmdbOffset);
        return season is { } number && Episodes(series.Id, number).Any(e => LastNumber(e) > offset);
    }

    private IEnumerable<BaseItem> ByIds(BaseItemKind kind, int? tvdb, int? tmdb)
    {
        var ids = new Dictionary<string, string>();
        if (tvdb is { } a)
        {
            ids["Tvdb"] = a.ToString(CultureInfo.InvariantCulture);
        }

        if (tmdb is { } b)
        {
            ids["Tmdb"] = b.ToString(CultureInfo.InvariantCulture);
        }

        return ids.Count == 0 ? [] : items.GetItemList(new InternalItemsQuery { IncludeItemTypes = [kind], HasAnyProviderId = ids, Recursive = true });
    }

    private IEnumerable<Episode> Episodes(Guid seriesId, int season)
        => items.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [seriesId],
            ParentIndexNumber = season,
            IsVirtualItem = false,
            Recursive = true,
        }).OfType<Episode>();
}
