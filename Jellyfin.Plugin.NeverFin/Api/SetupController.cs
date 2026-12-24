using System.Net.Mime;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The channels of the server. For administrators only. Keys and passwords go in and never come out.
/// </summary>
[ApiController]
[Route("NeverFin/Setup")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public class SetupController(Store store, ChannelList channels, Connector connector, Courier courier, SourceClient sources, IUserManager users, ILogger<SetupController> logger) : ControllerBase
{
    /// <summary>
    /// Gets the channels, the people and what happened lately.
    /// </summary>
    /// <returns>The state of the setup.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<SetupDto> GetSetup()
    {
        var (connections, activity, waiting) = store.Read(s => (s.Connections.ToLookup(c => c.UserId), s.Activity.Take(30).ToList(), s.Outbox.Count + s.Finished.Count));
        return new SetupDto(
            [.. channels.All.Select(c => ToDto(c, store.Settings(c.Id)))],
            [.. users.GetUsers().OrderBy(u => u.Username, StringComparer.CurrentCultureIgnoreCase).Select(u => new PersonSummaryDto(
                u.Id,
                u.Username,
                [.. connections[u.Id].Where(c => store.Settings(c.Channel) is not null).Select(c => new ConnectionDto(c.Channel, c.Name, c.Confirmed))]))],
            waiting,
            activity);
    }

    /// <summary>
    /// Checks the settings of a channel with its service and saves them only when they work.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="request">What the admin wrote.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The name to show, or what is wrong.</returns>
    [HttpPost("Channels/{channel}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ResultDto>> SaveChannel([FromRoute] string channel, [FromBody] FieldsDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (channels.Find(channel) is not { } found)
        {
            return NotFound();
        }

        var (saved, settings) = (store.Settings(channel), new ChannelSettings());
        foreach (var field in found.Fields)
        {
            var value = request.Values.GetValueOrDefault(field.Name)?.Trim() ?? string.Empty;
            settings.Values[field.Name] = value.Length == 0 && !field.IsSecret ? field.Default : value;
            if (field.Type == "url")
            {
                settings.Values[field.Name] = settings[field.Name].TrimEnd('/');
                if (!ChannelHttp.IsSafeServer(settings[field.Name]))
                {
                    return new ResultDto("server");
                }
            }
        }

        // An empty key means "the one you have", but only for the very server it was saved with.
        var isSamePlace = saved is not null && found.Fields.Where(f => !f.IsSecret).All(f => saved[f.Name].TrimEnd('/') == settings[f.Name]);
        foreach (var field in found.Fields.Where(f => f.IsSecret && settings[f.Name].Length == 0 && saved?[f.Name].Length > 0))
        {
            if (isSamePlace)
            {
                settings.Values[field.Name] = saved![field.Name];
            }
            else if (field.IsRequired || (field.With is { } other && settings[other].Length > 0))
            {
                return new ResultDto("again");
            }

            // Otherwise empty means none: the new server may not ask for a key.
        }

        if (found.Fields.Any(f => f.IsRequired && settings[f.Name].Length == 0))
        {
            return new ResultDto("empty");
        }

        try
        {
            // Until the service says yes, the settings in use stay exactly as they are.
            settings = await found.CheckAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin cannot use a channel: {Reason}", e.Message);
            return new ResultDto(e.Key);
        }

        await connector.CancelAsync(channel).ConfigureAwait(false);
        if (found.ConnectBy == ConnectBy.Start ? saved?.Name != settings.Name : found.Fields.Any(f => f.Type == "url" && saved?[f.Name].TrimEnd('/') != settings[f.Name]))
        {
            // A chat belongs to its bot, and a topic to its server.
            store.Change(s => s.Connections.RemoveAll(c => c.Channel == channel));
        }

        store.SetSettings(channel, settings);
        courier.RetryNow();
        return new ResultDto(null, settings.Name);
    }

    /// <summary>
    /// Forgets a channel and the addresses of everybody on it.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Channels/{channel}/Remove")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> RemoveChannel([FromRoute] string channel)
    {
        await connector.CancelAsync(channel).ConfigureAwait(false);
        store.SetSettings(channel, null);
        store.Change(s => s.Remove(channel));
        return NoContent();
    }

    /// <summary>
    /// Forgets the channels, the people and the history.
    /// </summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Forget")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Forget()
    {
        foreach (var channel in channels.All)
        {
            await connector.CancelAsync(channel.Id).ConfigureAwait(false);
        }

        store.Clear();
        sources.CleanUp(TimeSpan.Zero);
        return NoContent();
    }

    private static ChannelDto ToDto(IChannel channel, ChannelSettings? settings) => new(
        channel.Id,
        settings is not null,
        settings?.Name ?? string.Empty,
        channel.ConnectBy.ToString(),
        [.. channel.Fields.Select(f => new FieldDto(f.Name, f.Type, f.IsRequired, f.IsAdvanced, f.IsSecret ? string.Empty : settings?[f.Name] ?? f.Default, f.IsSecret && settings?[f.Name].Length > 0))],
        channel.PersonField is { } p ? new FieldDto(p.Name, p.Type, p.IsRequired, p.IsAdvanced, string.Empty, false) : null);
}

/// <summary>How far the setup has come.</summary>
/// <param name="Channels">The channels.</param>
/// <param name="People">The Jellyfin users.</param>
/// <param name="Waiting">How many stories and messages are waiting.</param>
/// <param name="Activity">What happened lately, newest first.</param>
public record SetupDto(IReadOnlyList<ChannelDto> Channels, IReadOnlyList<PersonSummaryDto> People, int Waiting, IReadOnlyList<Happening> Activity);

/// <summary>A channel.</summary>
/// <param name="Id">The ID.</param>
/// <param name="IsReady">The admin set it up.</param>
/// <param name="Name">The name to show, such as the name of the bot.</param>
/// <param name="ConnectBy">How a person connects: Address, Code or Start.</param>
/// <param name="Fields">What the admin fills in.</param>
/// <param name="PersonField">What the person fills in.</param>
public record ChannelDto(string Id, bool IsReady, string Name, string ConnectBy, IReadOnlyList<FieldDto> Fields, FieldDto? PersonField);

/// <summary>Something to fill in.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type of the input.</param>
/// <param name="IsRequired">It cannot be empty.</param>
/// <param name="IsAdvanced">Few people need it.</param>
/// <param name="Value">What it contains; always empty for a secret.</param>
/// <param name="IsSaved">There is a saved secret.</param>
public record FieldDto(string Name, string Type, bool IsRequired, bool IsAdvanced, string Value, bool IsSaved);

/// <summary>A Jellyfin user.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Connections">Where their messages go.</param>
public record PersonSummaryDto(Guid Id, string Name, IReadOnlyList<ConnectionDto> Connections);

/// <summary>Where the messages of a person go.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Name">The name there.</param>
/// <param name="Confirmed">The test message arrived.</param>
public record ConnectionDto(string Channel, string Name, bool Confirmed);

/// <summary>What was written in a form. Not a record: those write their content wherever they are logged.</summary>
public sealed class FieldsDto
{
    /// <summary>Gets the values by field.</summary>
    public Dictionary<string, string> Values { get; init; } = [];
}

/// <summary>How an action went.</summary>
/// <param name="Problem">The last part of the key of the text that explains the problem; null when it went well.</param>
/// <param name="Name">The name to show.</param>
public record ResultDto(string? Problem, string? Name = null);
