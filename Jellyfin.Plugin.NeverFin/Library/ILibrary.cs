using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Library;

/// <summary>
/// What NeverFin needs from Jellyfin, in one place, so that everything else can be tested without a server.
/// </summary>
public interface ILibrary
{
    /// <summary>Gets the language of the server.</summary>
    string Language { get; }

    /// <summary>
    /// Reads the season or film an item belongs to.
    /// </summary>
    /// <param name="itemId">An episode, a season or a film.</param>
    /// <returns>The media, or null for anything else, specials included.</returns>
    LibraryMedia? Read(Guid itemId);

    /// <summary>
    /// Tells whether a user may see an item. Jellyfin believes whoever says to have watched something, also when it is hidden from them.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether they may.</returns>
    bool CanSee(Guid userId, Guid itemId);

    /// <summary>
    /// Tells whether an item is there and a user may not see it. One that was deleted hides nothing.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The item.</param>
    /// <returns>Whether it is kept from them.</returns>
    bool IsHidden(Guid userId, Guid itemId);

    /// <summary>
    /// Finds the episodes that a person has not seen yet, in the season of an episode.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The episode.</param>
    /// <returns>The episodes; none for a film.</returns>
    IReadOnlySet<Guid> Unseen(Guid userId, Guid itemId);

    /// <summary>
    /// Finds the seasons a person has seen the last episode of, and the films they have seen.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>Each with when they saw it, the latest first.</returns>
    IEnumerable<(LibraryMedia Media, DateTimeOffset At)> Seen(Guid userId);

    /// <summary>
    /// Finds which item has the picture of a season or a film.
    /// </summary>
    /// <param name="itemId">The season or the film.</param>
    /// <returns>The season, its series or the film; null when none has one.</returns>
    Guid? Picture(Guid itemId);

    /// <summary>
    /// Tells whether the library has episodes of a later season of the same series.
    /// </summary>
    /// <param name="seasonId">The season.</param>
    /// <returns>Whether it does.</returns>
    bool HasLaterSeason(Guid seasonId);

    /// <summary>
    /// Looks for seasons and films by title.
    /// </summary>
    /// <param name="title">A part of the title.</param>
    /// <returns>The first ones, in order.</returns>
    IReadOnlyList<LibraryEntry> Search(string title);

    /// <summary>
    /// Gets a user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The user, or null when it is gone.</returns>
    LibraryUser? GetUser(Guid userId);

    /// <summary>
    /// Looks for an anime in the library.
    /// </summary>
    /// <param name="userId">Who is asking.</param>
    /// <param name="ids">The anime.</param>
    /// <param name="episodes">How many episodes it has, when it is known.</param>
    /// <returns>Whether it is there and the user may see it.</returns>
    Presence Find(Guid userId, AnimeIds ids, int? episodes);

    /// <summary>
    /// Finds the browser or app of a session, when what is written there is fine for everybody who is watching.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="sessionId">The session.</param>
    /// <returns>The device; null when the session is gone, or shared with somebody under parental control.</returns>
    Screen? FindScreen(Guid userId, string sessionId);

    /// <summary>
    /// Shows a short message on the screen of a session, when it can show one.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="sessionId">The session.</param>
    /// <param name="title">The title.</param>
    /// <param name="text">One line.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>Whether it was sent.</returns>
    Task<bool> ShowAsync(Guid userId, string sessionId, string title, string text, CancellationToken cancellationToken);
}

/// <summary>Whether something is in the library.</summary>
public enum Presence
{
    /// <summary>It is not there.</summary>
    Absent,

    /// <summary>It is there, but the user may not see it.</summary>
    Hidden,

    /// <summary>The user can watch it.</summary>
    Visible,

    /// <summary>The user can watch it, and has already.</summary>
    Seen,
}

/// <summary>A season or film in the library.</summary>
/// <param name="Id">The season or the film.</param>
/// <param name="Title">The title of the series or film.</param>
/// <param name="IsLast">The item that was asked about is the last of its season.</param>
/// <param name="Finished">Its IDs and numbers.</param>
/// <param name="Episodes">The numbers of its episodes; empty for a film.</param>
public sealed record LibraryMedia(Guid Id, string Title, bool IsLast, FinishedItem Finished, IReadOnlyList<int> Episodes)
{
    /// <summary>Gets what to look for in the library to find it again; null when Jellyfin has not put its episodes in a season yet.</summary>
    public Guid? ItemId => Id == Guid.Empty ? null : Id;

    /// <summary>Gets the series of a season; null for a film.</summary>
    public Guid? SeriesId { get; init; }
}

/// <summary>A season or film found by title.</summary>
/// <param name="Id">The season or the film.</param>
/// <param name="Title">The title of the series or film.</param>
/// <param name="Season">The season; null for a film.</param>
/// <param name="Year">When it came out.</param>
public sealed record LibraryEntry(Guid Id, string Title, int? Season, int? Year)
{
    /// <summary>Gets the series of a season; null for a film.</summary>
    public Guid? SeriesId { get; init; }
}

/// <summary>What someone is watching on.</summary>
/// <param name="Device">Its ID, which is also in every request it makes.</param>
/// <param name="IsBrowser">It is Jellyfin's web app in a browser.</param>
public sealed record Screen(string Device, bool IsBrowser);

/// <summary>A Jellyfin user.</summary>
/// <param name="Name">The name.</param>
/// <param name="IsRestricted">Parental control hides something from this user.</param>
/// <param name="IsDisabled">They cannot sign in any more: nothing is told to them, and nothing about them is lost.</param>
/// <param name="IsAdmin">They look after the server.</param>
public sealed record LibraryUser(string Name, bool IsRestricted, bool IsDisabled = false, bool IsAdmin = false);

/// <summary>What depends on who is asking.</summary>
public static class ParentalControl
{
    /// <summary>
    /// Tells whether a series of a person is one they may not see any more: the limits can come after it was finished, or
    /// added by hand.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="user">What is known about them.</param>
    /// <param name="series">One of their series.</param>
    /// <returns>Whether nothing must be said about it, not even its title.</returns>
    public static bool IsHidden(this ILibrary library, LibraryUser user, Series series)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(series);
        if (series.ItemId is { } item)
        {
            var isHidden = library.IsHidden(series.UserId, item);
            if (isHidden || !user.IsRestricted || library.CanSee(series.UserId, item))
            {
                return isHidden;
            }
        }

        // It was removed, and may be there again with another ID; the versions before 0.10.0 did not even write which season
        // of the library it was. Its name is all there is.
        return user.IsRestricted
            && (series.IsAdded || library.Search(series.Title).Any(e => e.Title == series.Title && e.Season == series.Season && library.IsHidden(series.UserId, e.Id)));
    }

    /// <summary>
    /// Leaves out what a user should not see, and marks what is already in the library.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="userId">The user.</param>
    /// <param name="user">What is known about them.</param>
    /// <param name="story">The story.</param>
    /// <param name="toLearn">Keeps everything, and marks what is not told. Whoever is up to date with something on air must not hear next week that it came out, and what a child may not see today is news the day it is in their library.</param>
    /// <returns>The story for this user.</returns>
    public static AnimeStory Tailor(this ILibrary library, Guid userId, LibraryUser user, AnimeStory story, bool toLearn = false)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(story);
        var all = story.Watch.Select(w => (Watch: w, Presence: w.Ids is null ? Presence.Absent : library.Find(userId, w.Ids, w.Anime.Episodes))).ToList();
        bool IsTold(Presence presence) => presence == Presence.Visible || (presence == Presence.Absent && !user.IsRestricted);
        story = story with
        {
            Watch = [.. all.Where(w => toLearn || IsTold(w.Presence)).Select(w => w.Watch with { InLibrary = w.Presence is Presence.Visible or Presence.Seen, IsUntold = !IsTold(w.Presence) })],
            HasSeen = story.HasSeen || all.Exists(w => w.Presence == Presence.Seen),
            IsFiltered = story.IsFiltered || user.IsRestricted,
        };
        return user.IsRestricted ? story with { Books = [.. story.Books.Where(b => b.Book.IsForEveryone).Select(b => b with { Book = b.Book with { Related = [] } })] } : story;
    }
}
