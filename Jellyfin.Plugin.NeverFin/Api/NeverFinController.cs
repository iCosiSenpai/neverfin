using System.Net.Mime;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Web;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The settings of the server and the check of its library. For administrators only.
/// </summary>
[ApiController]
[Route("NeverFin")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public class NeverFinController(
    Localizer localizer,
    ILibraryManager libraryManager,
    IServerApplicationHost server,
    WebScreens screens,
    Recognition recognition,
    Store store) : ControllerBase
{
    /// <summary>
    /// The IDs that let NeverFin recognise a series.
    /// </summary>
    private static readonly string[] _usableIds = ["AniList", "AniDB", "Tvdb", "Tmdb"];

    /// <summary>
    /// Gets versions, settings and languages.
    /// </summary>
    /// <returns>The status of the plugin.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<StatusDto> GetStatus()
        => new StatusDto(
            Plugin.Instance!.Version.ToString(3),
            server.ApplicationVersionString,
            screens.IsInstalled,
            Plugin.Instance.Configuration.WebPopup,
            Plugin.Instance.Configuration.SeasonNotes,
            Plugin.Instance.Configuration.TitleSearch);

    /// <summary>
    /// Saves the settings.
    /// </summary>
    /// <param name="settings">The new settings.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Settings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> SaveSettings([FromBody] ServerSettingsDto settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Language is not (null or "auto") && !localizer.Languages.Contains(settings.Language))
        {
            return BadRequest();
        }

        var plugin = Plugin.Instance!;
        plugin.Configuration.Language = settings.Language ?? plugin.Configuration.Language;
        plugin.Configuration.WebPopup = settings.WebPopup ?? plugin.Configuration.WebPopup;
        plugin.Configuration.SeasonNotes = settings.SeasonNotes ?? plugin.Configuration.SeasonNotes;
        plugin.Configuration.TitleSearch = settings.TitleSearch ?? plugin.Configuration.TitleSearch;
        plugin.SaveConfiguration();
        if (!plugin.Configuration.TitleSearch)
        {
            await recognition.ForgetAsync().ConfigureAwait(false); // also those already in the queue stay here
        }

        return NoContent();
    }

    /// <summary>
    /// Counts the series NeverFin can recognise and names the ones it cannot. Those without an ID are looked for by title in
    /// the meantime: the page asks again until there is nothing left to check.
    /// </summary>
    /// <returns>The result of the check.</returns>
    [HttpGet("Library")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<LibraryDto> GetLibrary()
    {
        var series = libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Series],
            Recursive = true,
        }).OfType<Series>().ToList();
        var said = store.Read(s => s.Corrections.Where(c => c.Anime is not null && c.Item.Season is not null).ToList());
        bool IsSaid(Series one) => said.Exists(c => c.SeriesId == one.Id
            || (c.Title == one.Name && (c.SeriesId is null || (c.Item.Name?.Year is { } year && year == JellyfinLibrary.YearOf(one)))));
        var without = series
            .Where(s => !_usableIds.Any(id => !string.IsNullOrEmpty(s.GetProviderId(id))) && !IsSaid(s))
            .Select(s => (s.Name, Key: JellyfinLibrary.NameOf(s)))
            .ToList();
        var known = recognition.Look([.. without.Select(s => s.Key).OfType<LibraryName>()]);
        var checking = recognition.IsWorking ? without.Count(s => s.Key is not null && !known.ContainsKey(s.Key)) : 0;
        var unknown = without
            .Where(s => s.Key is null || (known.TryGetValue(s.Key, out var anime) ? anime is null : checking == 0))
            .Select(s => s.Name)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new LibraryDto(series.Count, series.Count - unknown.Count - checking, unknown.Take(50).ToList(), checking, known.Values.Count(a => a is not null), recognition.IsPaused, GetUnclear());
    }

    /// <summary>The seasons somebody finished and nobody could tell which they are, until the admin says it.</summary>
    private List<UnclearDto> GetUnclear()
    {
        var some = store.Read(s => s.Activity.Where(a => a is { Reason: "unclear", ItemId: not null }).DistinctBy(a => a.ItemId).Where(a => !s.Corrections.Exists(c => c.ItemId == a.ItemId)).ToList());
        return [.. some.Where(a => libraryManager.GetItemById(a.ItemId!.Value) is not null).Take(20).Select(a => new UnclearDto(a.ItemId!.Value, a.Title))];
    }
}

/// <summary>The status of the plugin.</summary>
/// <param name="Version">The plugin's version.</param>
/// <param name="Server">The server's version.</param>
/// <param name="HasWebPopup">File Transformation is there, so the browser can show the whole message.</param>
/// <param name="WebPopup">The admin wants it to.</param>
/// <param name="SeasonNotes">The page of a season says where to continue reading.</param>
/// <param name="TitleSearch">Series without an ID are looked for by title.</param>
public record StatusDto(string Version, string Server, bool HasWebPopup, bool WebPopup, bool SeasonNotes, bool TitleSearch);

/// <summary>The settings of the server that the page can change. What is missing stays as it is.</summary>
/// <param name="Language">"auto" or a language code.</param>
/// <param name="WebPopup">The browser shows the whole message.</param>
/// <param name="SeasonNotes">The page of a season says where to continue reading.</param>
/// <param name="TitleSearch">Series without an ID are looked for by title.</param>
public record ServerSettingsDto(string? Language = null, bool? WebPopup = null, bool? SeasonNotes = null, bool? TitleSearch = null);

/// <summary>The settings a person can change on their page.</summary>
/// <param name="Language">"auto" or a language code.</param>
public record SettingsDto(string Language);

/// <summary>The series NeverFin can and cannot recognise.</summary>
/// <param name="Total">All the series.</param>
/// <param name="Recognised">The series it knows.</param>
/// <param name="Unknown">The names of the first series it does not.</param>
/// <param name="Checking">How many are being looked for right now.</param>
/// <param name="ByTitle">How many it knows only by their title.</param>
/// <param name="IsPaused">AniList did not answer: the other titles are looked for later.</param>
/// <param name="Unclear">The seasons of known series that could be more than one.</param>
public record LibraryDto(int Total, int Recognised, IReadOnlyList<string> Unknown, int Checking, int ByTitle, bool IsPaused, IReadOnlyList<UnclearDto> Unclear);

/// <summary>A season that could be more than one anime.</summary>
/// <param name="Id">The season in the library.</param>
/// <param name="Title">Its title.</param>
public record UnclearDto(Guid Id, string Title);
