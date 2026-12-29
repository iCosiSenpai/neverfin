using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>A Jellyfin with only what a test puts in it.</summary>
internal sealed class FakeLibrary : ILibrary
{
    /// <summary>A person who is there when a test asks for them by hand.</summary>
    public static readonly Guid Someone = Guid.Parse("5b8a1c0e-0000-0000-0000-0000000000aa");

    public string Language => "en-US";

    /// <summary>Gets the users; true when parental control hides something from them.</summary>
    public Dictionary<Guid, bool> People { get; } = [];

    public HashSet<Guid> Admins { get; } = [];

    /// <summary>Gets the seasons, all of them of Solo Leveling.</summary>
    public Dictionary<Guid, FinishedItem> Items { get; } = [];

    public Presence Presence { get; set; }

    /// <summary>Gets the users who cannot sign in any more.</summary>
    public HashSet<Guid> Disabled { get; } = [];

    /// <summary>Gets the items that nobody may see.</summary>
    public HashSet<Guid> Secret { get; } = [];

    /// <summary>Gets or sets the user Jellyfin cannot answer about.</summary>
    public Guid? Broken { get; set; }

    /// <summary>Gets the numbers of the episodes there are, when some are missing.</summary>
    public Dictionary<Guid, IReadOnlyList<int>> Episodes { get; } = [];

    /// <summary>Gets or sets what a search finds.</summary>
    public IReadOnlyList<LibraryEntry> Found { get; set; } = [];

    /// <summary>Gets or sets what the person is watching on.</summary>
    public Screen? Screen { get; set; }

    public bool PopupFails { get; set; }

    /// <summary>Gets or sets what happens while the message is on its way to the screen.</summary>
    public Action? WhileShowing { get; set; }

    public List<(string Session, string Title, string Text)> Shown { get; } = [];

    /// <summary>Gets which series a season is of, for those that say it.</summary>
    public Dictionary<Guid, Guid> SeriesOf { get; } = [];

    public LibraryMedia? Read(Guid itemId) => itemId == Broken ? throw new InvalidOperationException("database is locked") : Items.TryGetValue(itemId, out var item) ? new LibraryMedia(itemId, "Solo Leveling", true, item, Episodes.GetValueOrDefault(itemId, [.. Enumerable.Range(1, item.LastEpisode)])) { SeriesId = SeriesOf.TryGetValue(itemId, out var series) ? series : null } : null;

    public bool CanSee(Guid userId, Guid itemId) => (itemId == Broken || Items.ContainsKey(itemId)) && !Secret.Contains(itemId);

    public bool IsHidden(Guid userId, Guid itemId) => Items.ContainsKey(itemId) && Secret.Contains(itemId);

    /// <summary>Gets the seasons and films someone has seen, for each when.</summary>
    public Dictionary<Guid, DateTimeOffset> SeenBefore { get; } = [];

    public IReadOnlySet<Guid> Unseen(Guid userId, Guid itemId) => new HashSet<Guid>();

    public IEnumerable<(LibraryMedia Media, DateTimeOffset At)> Seen(Guid userId) => SeenBefore.OrderByDescending(s => s.Value).Select(s => (Read(s.Key)!, s.Value));

    public Guid? Picture(Guid itemId) => Items.ContainsKey(itemId) ? itemId : null;

    public bool HasLaterSeason(Guid seasonId) => Items.TryGetValue(seasonId, out var item) && Items.Values.Any(i => i.Tvdb == item.Tvdb && i.Season > item.Season);

    public IReadOnlyList<LibraryEntry> Search(string title) => Found;

    public LibraryUser? GetUser(Guid userId) => People.TryGetValue(userId, out var isRestricted) ? new LibraryUser("someone", isRestricted, Disabled.Contains(userId), Admins.Contains(userId)) : null;

    public Presence Find(Guid userId, AnimeIds ids, int? episodes) => userId == Broken ? throw new InvalidOperationException("database is locked") : Presence;

    public Screen? FindScreen(Guid userId, string sessionId) => Screen;

    public Task<bool> ShowAsync(Guid userId, string sessionId, string title, string text, CancellationToken cancellationToken)
    {
        if (PopupFails)
        {
            throw new InvalidOperationException("the session is gone");
        }

        WhileShowing?.Invoke();
        Shown.Add((sessionId, title, text));
        return Task.FromResult(true);
    }
}
