using System.Net.Mime;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// Shows what NeverFin would say about a season and lets an administrator correct it.
/// </summary>
/// <param name="store">Keeps the corrections.</param>
/// <param name="library">The library.</param>
/// <param name="resolver">Finds the stories.</param>
/// <param name="writer">Writes the messages.</param>
/// <param name="localizer">The texts.</param>
/// <param name="courier">Has the messages that are waiting.</param>
/// <param name="logger">The log.</param>
[ApiController]
[Route("NeverFin/Corrections")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public sealed partial class CorrectionsController(Store store, ILibrary library, StoryResolver resolver, MessageWriter writer, Localizer localizer, Courier courier, ILogger<CorrectionsController> logger) : ControllerBase
{
    /// <summary>
    /// Looks for seasons and films by title.
    /// </summary>
    /// <param name="query">A part of the title.</param>
    /// <returns>The seasons and films.</returns>
    [HttpGet("Search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<LibraryEntry>> Search([FromQuery] string? query)
        => Ok(string.IsNullOrWhiteSpace(query) ? [] : library.Search(query.Trim()));

    /// <summary>
    /// Gets what NeverFin would say about a season or film.
    /// </summary>
    /// <param name="itemId">The season or the film.</param>
    /// <param name="language">The language of the reader.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The message, or why there is none.</returns>
    [HttpGet("{itemId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PreviewDto>> Get([FromRoute] Guid itemId, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        if (library.Read(itemId) is not { } media)
        {
            return NotFound();
        }

        var correction = store.Read(s => s.FindCorrection(media));
        var form = new CorrectionDto(Link("anime", correction?.Anime), Link("manga", correction?.Book), correction?.Chapter, correction?.Volume, correction?.About);
        try
        {
            var (outcome, story) = await resolver.ResolveAsync(media.Finished, correction, cancellationToken).ConfigureAwait(false);
            var reason = outcome switch
            {
                Outcome.Found => null,
                Outcome.NotAnime => "notanime",
                Outcome.Adult => "adult",
                Outcome.Unclear => correction?.Anime is null ? "unclear" : "anilist",
                _ => "notover",
            };
            return new PreviewDto(
                media.Title,
                media.Finished.Season,
                reason,
                story is null ? null : Link("anime", story.AniListId),
                story is null ? null : writer.Write(localizer.Choose(language, library.Language), media.Title, media.Finished.Season, story),
                [.. (story?.Books ?? []).Select(b => new BookDto(b.AniListId, b.Book.Title, b.Book.IsNovel))],
                correction is not null,
                form);
        }
        catch (SourceException)
        {
            return new PreviewDto(media.Title, media.Finished.Season, "sources", null, null, [], correction is not null, form);
        }
    }

    /// <summary>
    /// Saves a correction, once it is clear that it changes the message; an empty one takes it away.
    /// </summary>
    /// <param name="itemId">The season or the film.</param>
    /// <param name="request">The correction.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What is wrong, if anything.</returns>
    [HttpPost("{itemId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ResultDto>> Save([FromRoute] Guid itemId, [FromBody] CorrectionDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (library.Read(itemId) is not { } media)
        {
            return NotFound();
        }

        if (!TryRead(request.Anime, "anime", out var anime) || !TryRead(request.Book, "manga", out var book))
        {
            return new ResultDto("anilist");
        }

        if (request.Chapter is < 1 or > 100_000 || request.Volume is < 1 or > 10_000)
        {
            return new ResultDto("number");
        }

        var correction = new Correction(media.Id, media.Title, media.Finished, anime, book, request.Chapter, request.Volume, request.About);
        var isEmpty = correction is { Anime: null, Book: null, Chapter: null, Volume: null };
        if (!isEmpty && await FindProblemAsync(media, correction, cancellationToken).ConfigureAwait(false) is { } problem)
        {
            return new ResultDto(problem);
        }

        store.Change(s =>
        {
            s.Corrections.RemoveAll(c => c.IsAbout(media));
            if (!isEmpty)
            {
                s.Corrections.Add(correction);
            }
        });
        try
        {
            await courier.CorrectAsync(correction, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceException e)
        {
            logger.LogWarning("NeverFin could not correct a message that is waiting: {Reason}", e.Message);
        }

        return new ResultDto(null);
    }

    /// <summary>
    /// Tries a correction: one that changes nothing would look saved and be useless.
    /// </summary>
    private async Task<string?> FindProblemAsync(LibraryMedia media, Correction correction, CancellationToken cancellationToken)
    {
        try
        {
            var (outcome, story) = await resolver.ResolveAsync(media.Finished, correction, cancellationToken).ConfigureAwait(false);
            if (outcome == Outcome.Unclear && correction.Anime is not null)
            {
                return "anilist";
            }

            if (story is null || correction is { Book: null, Chapter: null, Volume: null })
            {
                return null;
            }

            var about = correction.Book ?? correction.About;
            var book = story.Books.FirstOrDefault(b => about is null || b.AniListId == about);
            return book is null ? "nobook" : book.Book.IsNovel && correction is { Chapter: not null, Volume: null } ? "novel" : null;
        }
        catch (SourceException)
        {
            return "sources";
        }
    }

    private static string? Link(string kind, int? id) => id is { } number ? $"https://anilist.co/{kind}/{number}" : null;

    /// <summary>
    /// Reads the address of a page of AniList, or only its number.
    /// </summary>
    private static bool TryRead(string? text, string kind, out int? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (AniListPage().Match(text.Trim()) is { Success: true } match
            && (match.Groups[1].Length == 0 || match.Groups[1].Value == kind)
            && int.TryParse(match.Groups[2].Value, out var number) && number > 0)
        {
            id = number;
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"^(?:(?:https?://)?(?:www\.)?anilist\.co/(anime|manga)/)?(\d{1,9})(?:[/?#].*)?$")]
    private static partial Regex AniListPage();
}

/// <summary>What NeverFin would say.</summary>
/// <param name="Title">The title in the library.</param>
/// <param name="Season">The season; null for a film.</param>
/// <param name="Problem">The last part of the key of the text that says why there is no message.</param>
/// <param name="Anime">The anime it recognised, on AniList.</param>
/// <param name="Message">The message.</param>
/// <param name="Books">The books it is about.</param>
/// <param name="IsCorrected">The admin corrected it.</param>
/// <param name="Correction">The correction, as in the form.</param>
public record PreviewDto(string Title, int? Season, string? Problem, string? Anime, Message? Message, IReadOnlyList<BookDto> Books, bool IsCorrected, CorrectionDto Correction);

/// <summary>A book.</summary>
/// <param name="Id">Its ID on AniList.</param>
/// <param name="Title">The title.</param>
/// <param name="IsNovel">It is a novel.</param>
public record BookDto(int Id, string Title, bool IsNovel);

/// <summary>A correction. What is empty is left to NeverFin.</summary>
/// <param name="Anime">The anime on AniList: its address or number.</param>
/// <param name="Book">The book on AniList: its address or number.</param>
/// <param name="Chapter">The last chapter the anime covers.</param>
/// <param name="Volume">The last volume the anime covers.</param>
/// <param name="About">The ID of the book the numbers are about, when there are two.</param>
public record CorrectionDto(string? Anime, string? Book, int? Chapter, int? Volume, int? About = null);
