using System.Net.Mime;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Web;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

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
/// <param name="notes">Has the lines on the pages of the seasons.</param>
[ApiController]
[Route("NeverFin/Corrections")]
[Authorize(Policy = Policies.RequiresElevation)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Produces(MediaTypeNames.Application.Json)]
public sealed partial class CorrectionsController(Store store, ILibrary library, StoryResolver resolver, MessageWriter writer, Localizer localizer, Courier courier, SeasonNotes notes) : ControllerBase
{
    /// <summary>One correction at a time: of two for the same season the last one asked for is the one that counts.</summary>
    private static readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>
    /// Gets what was corrected so far.
    /// </summary>
    /// <returns>The seasons and films.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<CorrectedDto>> GetAll() => Ok(store.Read(s => s.Corrections.ToList())
        .Select(c => new CorrectedDto(Locate(c), c.ItemId, c.Title, c.Item.Season))
        .OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(c => c.Season));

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
            var (outcome, story) = await resolver.ResolveAsync(store.Read(s => s.Complete(media)).Finished, correction, cancellationToken).ConfigureAwait(false);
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
                [.. (story?.Books ?? []).Select(b => new BookDto(b.AniListId, b.Book.Title, b.Book.IsNovel, b.End.NextChapter - 1, b.End.Point?.Volume))],
                correction is not null,
                form,
                story?.Doubt is not null);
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
            // It is not in the library any more: all that can be done is taking the correction away.
            var isGone = false;
            store.Change(s => isGone = request == new CorrectionDto(null, null, null, null) && s.Corrections.RemoveAll(c => c.ItemId == itemId) > 0);
            return isGone ? new ResultDto(null) : NotFound();
        }

        if (!TryRead(request.Anime, "anime", out var anime))
        {
            return new ResultDto("anilist", Field: nameof(request.Anime));
        }

        if (!TryRead(request.Book, "manga", out var book))
        {
            return new ResultDto("anilist.manga", Field: nameof(request.Book));
        }

        if (request.Chapter is < 1 or > 100_000)
        {
            return new ResultDto("number", Field: nameof(request.Chapter));
        }

        if (request.Volume is < 1 or > 10_000)
        {
            return new ResultDto("number", Field: nameof(request.Volume));
        }

        var correction = new Correction(media.Id, media.Title, media.Finished, anime, book, request.Chapter, request.Volume, request.About) { SeriesId = media.SeriesId };
        var isEmpty = correction is { Anime: null, Book: null, Chapter: null, Volume: null };
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!isEmpty && await FindProblemAsync(media, correction, cancellationToken).ConfigureAwait(false) is { } problem)
            {
                return problem;
            }

            var before = await courier.RecogniseAsync(correction, cancellationToken).ConfigureAwait(false);
            store.Change(s =>
            {
                s.Corrections.RemoveAll(c => c.IsAbout(media));
                if (!isEmpty)
                {
                    s.Corrections.Add(correction);
                }
            });
            notes.Forget();

            // It is saved: whoever leaves the page now does not leave the rest undone.
            await courier.CorrectAsync(correction, before, CancellationToken.None).ConfigureAwait(false);
            return new ResultDto(null);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>
    /// Tries a correction: one that changes nothing would look saved and be useless.
    /// </summary>
    private async Task<ResultDto?> FindProblemAsync(LibraryMedia media, Correction correction, CancellationToken cancellationToken)
    {
        try
        {
            var (outcome, story) = await resolver.ResolveAsync(store.Read(s => s.Complete(media)).Finished, correction, cancellationToken).ConfigureAwait(false);
            if (outcome == Outcome.Unclear && correction.Anime is not null)
            {
                return new ResultDto("anilist", Field: nameof(correction.Anime));
            }

            if (correction.Anime is { } said)
            {
                // What people follow changes with it: if a source is down, better to know before anything is saved.
                await resolver.MeetAsync(said, cancellationToken).ConfigureAwait(false);
            }

            if (outcome is Outcome.Unclear or Outcome.NotAnime)
            {
                return new ResultDto("needsanime", Field: nameof(correction.Anime)); // nobody knows which anime the rest is about
            }

            if (story is null || outcome != Outcome.Found || correction is { Book: null, Chapter: null, Volume: null })
            {
                return null;
            }

            var about = correction.Book ?? correction.About;
            var book = story.Books.FirstOrDefault(b => about is null || b.AniListId == about);
            return book is null ? new ResultDto("nobook", Field: nameof(correction.Book))
                : book.Book.IsNovel && correction is { Chapter: not null, Volume: null } ? new ResultDto("novel", Field: nameof(correction.Volume))
                : correction.Chapter is not null && !book.Book.IsNovel && book.IsChapterPastTheEnd ? new ResultDto("pasttheend", Field: nameof(correction.Chapter))
                : correction.Volume is not null && book.IsVolumePastTheEnd ? new ResultDto("pasttheend", Field: nameof(correction.Volume))
                : null;
        }
        catch (SourceException)
        {
            return new ResultDto("sources");
        }
    }

    /// <summary>
    /// Finds the season or film a correction is about: Jellyfin gives a new ID to what is removed and added again.
    /// </summary>
    private Guid? Locate(Correction correction) => library.Read(correction.ItemId)?.Id
        ?? library.Search(correction.Title).Where(e => e.Season == correction.Item.Season).Select(e => library.Read(e.Id)).FirstOrDefault(m => m is not null && correction.IsAbout(m))?.Id;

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

    [GeneratedRegex(@"^(?:(?:https?://)?(?:www\.)?anilist\.co/(anime|manga)/)?([0-9]{1,9})(?:[/?#].*)?$")]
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
/// <param name="IsDoubtful">It cannot tell whether the library has the end of the season.</param>
public record PreviewDto(string Title, int? Season, string? Problem, string? Anime, Message? Message, IReadOnlyList<BookDto> Books, bool IsCorrected, CorrectionDto Correction, bool IsDoubtful = false);

/// <summary>A season or film that was corrected.</summary>
/// <param name="Id">The season or the film; null when it is not in the library any more.</param>
/// <param name="Correction">The ID it had when it was corrected.</param>
/// <param name="Title">The title of the series or film.</param>
/// <param name="Season">The season; null for a film.</param>
public record CorrectedDto(Guid? Id, Guid Correction, string Title, int? Season);

/// <summary>A book.</summary>
/// <param name="Id">Its ID on AniList.</param>
/// <param name="Title">The title.</param>
/// <param name="IsNovel">It is a novel.</param>
/// <param name="Chapter">The last chapter the anime covers, as far as NeverFin knows.</param>
/// <param name="Volume">The last volume.</param>
public record BookDto(int Id, string Title, bool IsNovel, int? Chapter, int? Volume);

/// <summary>A correction. What is empty is left to NeverFin.</summary>
/// <param name="Anime">The anime on AniList: its address or number.</param>
/// <param name="Book">The book on AniList: its address or number.</param>
/// <param name="Chapter">The last chapter the anime covers.</param>
/// <param name="Volume">The last volume the anime covers.</param>
/// <param name="About">The ID of the book the numbers are about, when there are two.</param>
public record CorrectionDto(string? Anime, string? Book, int? Chapter, int? Volume, int? About = null);
