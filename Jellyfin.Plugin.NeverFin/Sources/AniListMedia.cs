using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>An anime or a book on AniList. Lists of relations are filled only for the media asked for.</summary>
public sealed record AniListMedia
{
    /// <summary>Gets the ID.</summary>
    public int Id { get; init; }

    /// <summary>Gets ANIME or MANGA.</summary>
    public string? Type { get; init; }

    /// <summary>Gets TV, MOVIE, OVA, MANGA, NOVEL and so on.</summary>
    public string? Format { get; init; }

    /// <summary>Gets FINISHED, RELEASING, NOT_YET_RELEASED, CANCELLED or HIATUS.</summary>
    public string? Status { get; init; }

    /// <summary>Gets the number of episodes.</summary>
    public int? Episodes { get; init; }

    /// <summary>Gets the number of chapters, for complete books.</summary>
    public int? Chapters { get; init; }

    /// <summary>Gets its other names; only when it was looked for by title.</summary>
    public IReadOnlyList<string>? Synonyms { get; init; }

    /// <summary>Gets the number of volumes, for complete books.</summary>
    public int? Volumes { get; init; }

    /// <summary>Gets the country a book comes from, such as JP or KR.</summary>
    public string? CountryOfOrigin { get; init; }

    /// <summary>Gets what the anime comes from: MANGA, LIGHT_NOVEL, ORIGINAL and so on.</summary>
    public string? Source { get; init; }

    /// <summary>Gets a value indicating whether it is for adults.</summary>
    public bool IsAdult { get; init; }

    /// <summary>Gets the titles.</summary>
    public AniListTitle? Title { get; init; }

    /// <summary>Gets the first day.</summary>
    public AniListDate? StartDate { get; init; }

    /// <summary>Gets the related works.</summary>
    public AniListRelations? Relations { get; init; }

    /// <summary>Gets the title to show.</summary>
    [JsonIgnore]
    public string DisplayTitle => Title?.English ?? Title?.Romaji ?? Title?.Native ?? string.Empty;

    /// <summary>Gets every title.</summary>
    [JsonIgnore]
    public IEnumerable<string> Titles => new[] { Title?.English, Title?.Romaji, Title?.Native }.OfType<string>();
}

/// <summary>The titles of a work.</summary>
/// <param name="Romaji">In Latin letters.</param>
/// <param name="English">In English.</param>
/// <param name="Native">In the original language.</param>
public sealed record AniListTitle(string? Romaji, string? English, string? Native);

/// <summary>A date that may be incomplete.</summary>
/// <param name="Year">The year.</param>
/// <param name="Month">The month.</param>
/// <param name="Day">The day.</param>
public sealed record AniListDate(int? Year, int? Month, int? Day)
{
    /// <summary>Gets a number that sorts dates, with unknown ones last.</summary>
    [JsonIgnore]
    public int SortKey => ((Year ?? 9999) * 10000) + ((Month ?? 99) * 100) + (Day ?? 99);
}

/// <summary>The related works.</summary>
/// <param name="Edges">One per work.</param>
public sealed record AniListRelations(IReadOnlyList<AniListEdge> Edges);

/// <summary>A related work.</summary>
/// <param name="RelationType">SOURCE, SEQUEL, SPIN_OFF and so on.</param>
/// <param name="Node">The work.</param>
public sealed record AniListEdge(string RelationType, AniListMedia Node);
