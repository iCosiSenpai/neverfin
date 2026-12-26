using System.Globalization;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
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
/// <param name="userData">What each user has seen.</param>
/// <param name="configuration">The settings of the server.</param>
public sealed class JellyfinLibrary(ILibraryManager items, IUserManager users, ISessionManager sessions, IUserDataManager userData, IServerConfigurationManager configuration) : ILibrary
{
    /// <summary>
    /// How long the message stays on screen. Without it, the web app would open a window to close by hand.
    /// </summary>
    private const long ShowFor = 15_000;

    private const int MaxFound = 50;

    private static readonly string[] _ids = ["AniList", "AniDB", "Tvdb", "Tmdb"];

    /// <summary>Only the items: without this Jellyfin also reads the pictures, the IDs and what everybody has watched of each.</summary>
    private static DtoOptions Bare => new(false) { EnableImages = false, EnableUserData = false };

    /// <inheritdoc />
    public string Language => configuration.Configuration.UICulture;

    /// <inheritdoc />
    public LibraryMedia? Read(Guid itemId)
    {
        switch (Get(itemId))
        {
            case Movie film:
                return new LibraryMedia(film.Id, film.Name, true, new FinishedItem(null, 0, null, Id(film, "Tmdb"), Id(film, "AniList"), null) { AniDb = Id(film, "AniDB"), Name = NameOf(film) }, []);

            case Episode { ParentIndexNumber: > 0 and { } number, Series: { } series } episode:
                return Read(series, episode.Season, episode.Season?.Id ?? episode.SeasonId, number, LastNumber(episode));

            case Season { IndexNumber: > 0 and { } number, Series: { } series } season:
                return Read(series, season, season.Id, number, null);

            default:
                return null;
        }
    }

    /// <inheritdoc />
    public bool CanSee(Guid userId, Guid itemId) => users.GetUserById(userId) is { } user && Get(itemId)?.IsVisibleStandalone(user) == true;

    /// <inheritdoc />
    public bool IsHidden(Guid userId, Guid itemId) => Get(itemId) is { } item && !(users.GetUserById(userId) is { } user && item.IsVisibleStandalone(user));

    /// <inheritdoc />
    public IReadOnlySet<Guid> Unseen(Guid userId, Guid itemId)
    {
        if (Get(itemId) is not Episode { ParentIndexNumber: > 0 and { } number } episode || users.GetUserById(userId) is not { } user)
        {
            return new HashSet<Guid>();
        }

        // Of two versions of the same episode, one is enough.
        var all = Episodes(episode.SeriesId, number).ToList();
        var unseen = Episodes(episode.SeriesId, number, user, false).Select(e => e.Id).ToHashSet();
        var seen = all.Where(e => !unseen.Contains(e.Id)).Select(LastNumber).ToHashSet();
        return all.Where(e => unseen.Contains(e.Id) && !seen.Contains(LastNumber(e))).Select(e => e.Id).ToHashSet();
    }

    /// <inheritdoc />
    public IEnumerable<(LibraryMedia Media, DateTimeOffset At)> Seen(Guid userId)
    {
        if (users.GetUserById(userId) is not { } user)
        {
            return [];
        }

        // The furthest episode of each season is the only one that can be the last.
        var seen = items.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Episode, BaseItemKind.Movie],
            IsPlayed = true,
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = new DtoOptions(false) { EnableImages = false }, // when they were seen comes with the items
        });
        return seen.OfType<Episode>()
            .Where(e => e.ParentIndexNumber > 0)
            .GroupBy(e => (e.SeriesId, e.ParentIndexNumber))
            .Select(g => (BaseItem)g.MaxBy(LastNumber)!)
            .Concat(seen.OfType<Movie>())
            .Select(i => (Item: i, At: userData.GetUserData(user, i)?.LastPlayedDate ?? i.DateCreated))
            .OrderByDescending(i => i.At)
            .Select(i => (Media: Read(i.Item.Id), At: new DateTimeOffset(DateTime.SpecifyKind(i.At, DateTimeKind.Utc))))
            .Where(i => i.Media is { IsLast: true })
            .Select(i => (i.Media!, i.At));
    }

    /// <inheritdoc />
    public Guid? Picture(Guid itemId)
    {
        var item = Get(itemId);
        return new[] { item, (item as Season)?.Series }.FirstOrDefault(i => i?.HasImage(ImageType.Primary, 0) == true)?.Id;
    }

    /// <inheritdoc />
    public bool HasLaterSeason(Guid seasonId)
        => Get(seasonId) is Season { IndexNumber: { } number } season && items.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [season.SeriesId],
            MinParentAndIndexNumber = (number + 1, 0),
            IsVirtualItem = false,
            Recursive = true,
            Limit = 1,
            DtoOptions = Bare,
        }).Count > 0;

    /// <inheritdoc />
    public IReadOnlyList<LibraryEntry> Search(string title)
    {
        // Jellyfin compares with its own simplified titles: "Re:Zero" is kept as "re zero".
        var name = title.GetCleanValue();
        if (name.Length == 0)
        {
            return [];
        }

        var found = items.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Series, BaseItemKind.Movie],
            NameContains = name,
            OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)],
            Recursive = true,
            Limit = MaxFound,
            DtoOptions = Bare,
        });

        // The seasons of all of them with one question.
        var series = found.OfType<Series>().Select(s => s.Id).ToArray();
        var seasons = (series.Length == 0 ? [] : items.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Season], AncestorIds = series, Recursive = true, DtoOptions = Bare }))
            .OfType<Season>().Where(s => s.IndexNumber > 0).ToLookup(s => s.SeriesId);
        return [.. found.SelectMany(i => i is Series one
            ? seasons[one.Id]
                .OrderBy(s => s.IndexNumber)
                .Select(s => new LibraryEntry(s.Id, one.Name, s.IndexNumber, s.ProductionYear) { SeriesId = one.Id })
            : [new LibraryEntry(i.Id, i.Name, null, i.ProductionYear)]).Take(MaxFound)];
    }

    /// <inheritdoc />
    public LibraryUser? GetUser(Guid userId)
        => users.GetUserById(userId) is not { } user ? null : new LibraryUser(
            user.Username,
            user.MaxParentalRatingScore is not null
                || user.GetPreference(PreferenceKind.BlockUnratedItems).Length > 0
                || user.GetPreference(PreferenceKind.BlockedTags).Length > 0
                || user.GetPreference(PreferenceKind.AllowedTags).Length > 0,
            user.HasPermission(PermissionKind.IsDisabled),
            user.HasPermission(PermissionKind.IsAdministrator));

    /// <inheritdoc />
    public Presence Find(Guid userId, AnimeIds ids, int? episodes)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (users.GetUserById(userId) is not { } user)
        {
            return Presence.Absent;
        }

        var found = ids.TmdbMovies is { Count: > 0 } films
            ? films.SelectMany(id => ByIds(BaseItemKind.Movie, null, id)).Select(f => (Item: f, IsSeen: userData.GetUserData(user, f)?.Played == true)).ToList()
            : [.. ByIds(BaseItemKind.Series, ids.Tvdb, ids.Tmdb).Select(s => (Item: s, IsSeen: IsSeen(s, ids, episodes, user))).Where(s => s.IsSeen is not null).Select(s => (s.Item, s.IsSeen == true))];
        var visible = found.Where(i => i.Item.IsVisibleStandalone(user)).ToList();
        return found.Count == 0 ? Presence.Absent : visible.Count == 0 ? Presence.Hidden : visible.Exists(i => i.IsSeen) ? Presence.Seen : Presence.Visible;
    }

    /// <inheritdoc />
    public Screen? FindScreen(Guid userId, string sessionId)
        => FindSession(userId, sessionId) is { DeviceId.Length: > 0 } session ? new Screen(session.DeviceId, session.Client == "Jellyfin Web") : null;

    /// <inheritdoc />
    public async Task<bool> ShowAsync(Guid userId, string sessionId, string title, string text, CancellationToken cancellationToken)
    {
        // Jellyfin accepts commands for sessions with no open connection too, and silently loses them.
        if (FindSession(userId, sessionId) is not { } session
            || !session.SupportedCommands.Contains(GeneralCommandType.DisplayMessage)
            || session.SessionControllers?.Any(c => c.IsSessionActive) != true)
        {
            return false;
        }

        await sessions.SendMessageCommand(string.Empty, sessionId, new MessageCommand { Header = title, Text = text, TimeoutMs = ShowFor }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Tells whether an episode belongs to an anime that is only a part of a season.
    /// </summary>
    /// <param name="season">The season; 0 for the specials, where many unrelated things are together.</param>
    /// <param name="episode">The number of the episode.</param>
    /// <param name="offset">The number of the last episode before the anime.</param>
    /// <param name="episodes">How many episodes the anime has, when it is known.</param>
    /// <returns>True when it does; false when it cannot be told.</returns>
    internal static bool IsPart(int season, int episode, int offset, int? episodes)
        => episode > offset && (episodes is { } count ? episode <= offset + count : season > 0) && (season > 0 || offset > 0);

    /// <summary>
    /// Gets the numbers of an episode: one file may hold several.
    /// </summary>
    private static IEnumerable<int> Numbers(Episode episode) => episode.IndexNumber is { } first && LastNumber(episode) is var last && last - first is >= 0 and < 100
        ? Enumerable.Range(first, last - first + 1)
        : LastNumber(episode) is > 0 and var only ? [only] : [];

    /// <summary>
    /// Gets the number an episode ends at.
    /// </summary>
    /// <param name="episode">The episode.</param>
    /// <returns>The number; 0 when it has none.</returns>
    internal static int LastNumber(Episode episode) => episode.IndexNumberEnd ?? episode.IndexNumber ?? 0;

    /// <summary>
    /// Finds something. Jellyfin refuses to look for an empty ID, which is what an episode has when it is in no season yet.
    /// </summary>
    private BaseItem? Get(Guid itemId) => itemId == Guid.Empty ? null : items.GetItemById(itemId);

    /// <summary>
    /// Finds a session. The screen is shared: what is written for one person must be fine for the others too.
    /// </summary>
    private SessionInfo? FindSession(Guid userId, string sessionId)
        => sessions.Sessions.FirstOrDefault(s => s.Id == sessionId && s.ContainsUser(userId)) is { } session
            && !session.AdditionalUsers.Select(u => u.UserId).Append(session.UserId).Any(u => u != userId && GetUser(u) is { IsRestricted: true }) ? session : null;

    private static int? Id(BaseItem? item, string provider)
        => int.TryParse(item?.GetProviderId(provider), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    private LibraryMedia? Read(Series series, Season? season, Guid seasonId, int number, int? episode)
    {
        var numbers = Episodes(series.Id, number).SelectMany(Numbers).Distinct().Order().ToList();
        var last = numbers.LastOrDefault();
        return last == 0 ? null : new LibraryMedia(
            seasonId,
            series.Name,
            episode is null || episode == last,
            new FinishedItem(number, last, Id(series, "Tvdb"), Id(series, "Tmdb"), Id(series, "AniList"), Id(season, "AniList")) { AniDb = Id(series, "AniDB"), Name = NameOf(series) },
            numbers)
        {
            SeriesId = series.Id,
        };
    }

    /// <summary>
    /// Gets the year something came out, when the library knows it.
    /// </summary>
    /// <param name="item">The series or the film.</param>
    /// <returns>The year.</returns>
    internal static int? YearOf(BaseItem item) => item.ProductionYear ?? item.PremiereDate?.Year;

    /// <summary>
    /// Gets what a series or a film can be recognised by when its IDs lead nowhere. The title of something that has an ID is
    /// looked for only when it is animation and too new for the lists: nobody else needs to know what is in a library.
    /// </summary>
    /// <param name="item">The series or the film.</param>
    /// <returns>Its name; null when it must not be looked for.</returns>
    internal static LibraryName? NameOf(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var year = YearOf(item);
        var isAnimation = item.Genres.Any(g => g.StartsWith("Anim", StringComparison.OrdinalIgnoreCase));
        var isNewAnimation = isAnimation && year >= DateTime.UtcNow.Year - 1;
        return Plugin.Instance?.Configuration.TitleSearch != false && !string.IsNullOrWhiteSpace(item.Name) && (isNewAnimation || !_ids.Any(id => Id(item, id) is not null))
            ? new LibraryName(item.Name, string.IsNullOrWhiteSpace(item.OriginalTitle) ? null : item.OriginalTitle, year, item is Movie) { IsAnimation = isAnimation }
            : null;
    }

    /// <summary>
    /// Tells whether a person has seen the season of a series that an anime is; null when the series does not have it.
    /// </summary>
    private bool? IsSeen(BaseItem series, AnimeIds ids, int? episodes, User user)
    {
        var isTvdb = Id(series, "Tvdb") == ids.Tvdb && ids.TvdbSeason is not null;
        var (season, offset) = isTvdb ? (ids.TvdbSeason, ids.TvdbOffset) : (ids.TmdbSeason, ids.TmdbOffset);
        bool IsIn(IEnumerable<Episode> some) => some.Any(e => IsPart(season!.Value, LastNumber(e), offset, episodes));
        return season is { } number && IsIn(Episodes(series.Id, number)) ? !IsIn(Episodes(series.Id, number, user, false)) : null;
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

    private IEnumerable<Episode> Episodes(Guid seriesId, int season, User? user = null, bool? isPlayed = null)
        => items.GetItemList(new InternalItemsQuery(user)
        {
            IsPlayed = isPlayed,
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [seriesId],
            ParentIndexNumber = season,
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = Bare,
        }).OfType<Episode>();
}
