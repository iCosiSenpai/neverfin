using System.Net.Mime;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.NeverFin.Localization;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The endpoints behind the plugin's page. All of them are for administrators only.
/// </summary>
[ApiController]
[Route("NeverFin")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public class NeverFinController(
    Localizer localizer,
    ILibraryManager libraryManager,
    IServerApplicationHost server,
    IServerConfigurationManager serverConfiguration) : ControllerBase
{
    /// <summary>
    /// The IDs that let NeverFin recognise a series.
    /// </summary>
    private static readonly string[] _usableIds = ["AniList", "Tvdb", "Tmdb"];

    /// <summary>
    /// Gets the texts of the page.
    /// </summary>
    /// <param name="language">The language of the reader's Jellyfin.</param>
    /// <returns>Texts by key.</returns>
    [HttpGet("Strings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyDictionary<string, string>> GetStrings([FromQuery] string? language)
        => Ok(localizer.All(localizer.Choose(language, serverConfiguration.Configuration.UICulture), "page."));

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
            Plugin.Instance.Configuration.Language,
            localizer.Choose(serverConfiguration.Configuration.UICulture),
            localizer.Languages);

    /// <summary>
    /// Saves the settings.
    /// </summary>
    /// <param name="settings">The new settings.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Settings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult SaveSettings([FromBody] SettingsDto settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Language != "auto" && !localizer.Languages.Contains(settings.Language))
        {
            return BadRequest();
        }

        var plugin = Plugin.Instance!;
        plugin.Configuration.Language = settings.Language;
        plugin.SaveConfiguration();
        return NoContent();
    }

    /// <summary>
    /// Counts the series NeverFin can recognise and names the ones it cannot.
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
        var unknown = series
            .Where(s => !_usableIds.Any(id => !string.IsNullOrEmpty(s.GetProviderId(id))))
            .Select(s => s.Name)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new LibraryDto(series.Count, series.Count - unknown.Count, unknown.Take(50).ToList());
    }
}

/// <summary>The status of the plugin.</summary>
/// <param name="Version">The plugin's version.</param>
/// <param name="Server">The server's version.</param>
/// <param name="Language">The configured message language.</param>
/// <param name="ServerLanguage">The language "auto" stands for.</param>
/// <param name="Languages">The available languages.</param>
public record StatusDto(string Version, string Server, string Language, string ServerLanguage, IReadOnlyList<string> Languages);

/// <summary>The settings the page can change.</summary>
/// <param name="Language">"auto" or a language code.</param>
public record SettingsDto(string Language);

/// <summary>The series NeverFin can and cannot recognise.</summary>
/// <param name="Total">All the series.</param>
/// <param name="Recognised">The series with a usable ID.</param>
/// <param name="Unknown">The names of the first series without one.</param>
public record LibraryDto(int Total, int Recognised, IReadOnlyList<string> Unknown);
