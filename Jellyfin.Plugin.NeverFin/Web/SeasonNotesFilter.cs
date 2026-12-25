using System.Globalization;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.NeverFin.Api;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Web;

/// <summary>
/// Adds the line to the page of a season, and takes it out again when somebody saves what they were shown.
/// It runs inside Jellyfin's own requests, so whatever goes wrong here must not be noticed there.
/// </summary>
/// <param name="notes">The lines.</param>
/// <param name="logger">The log.</param>
public sealed class SeasonNotesFilter(SeasonNotes notes, ILogger<SeasonNotesFilter> logger) : IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var action = context.ActionDescriptor as ControllerActionDescriptor;

        // Always, even when it is off: the page may have been opened before.
        if (action is { ControllerName: "ItemUpdate", ActionName: "UpdateItem" })
        {
            foreach (var item in context.ActionArguments.Values.OfType<BaseItemDto>())
            {
                item.Overview = SeasonNotes.Remove(item.Overview);
            }
        }

        var done = await next().ConfigureAwait(false);
        if (action is { ControllerName: "UserLibrary", ActionName: "GetItem" or "GetItemLegacy" }
            && done.Result is ObjectResult { Value: BaseItemDto { Type: BaseItemKind.Season, IndexNumber: > 0 } season }
            && GetReader(context) is { } reader)
        {
            try
            {
                var languages = context.HttpContext.Request.GetTypedHeaders().AcceptLanguage.OrderByDescending(l => l.Quality ?? 1).Select(l => l.Value.Value);
                if (notes.Find(reader, season.Id, languages) is { } line)
                {
                    season.Overview = SeasonNotes.Add(season.Overview, line);
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "NeverFin could not add its line to a season");
            }
        }
    }

    /// <summary>
    /// Finds who is reading. Programs with an API key have nobody in front of them, and may copy what they get somewhere else.
    /// </summary>
    private static Guid? GetReader(ActionExecutingContext context)
        => !Guid.TryParse(context.HttpContext.User.FindFirst(MeController.UserClaim)?.Value, CultureInfo.InvariantCulture, out var id) || id == Guid.Empty ? null
            : context.ActionArguments.TryGetValue("userId", out var user) && user is Guid asked && asked != Guid.Empty ? asked
            : id;
}
