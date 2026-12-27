using System.Net.Mime;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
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
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Produces(MediaTypeNames.Application.Json)]
public class SetupController(Store store, ChannelList channels, Connector connector, Courier courier, SourceClient sources, Recognition recognition, IUserManager users, ILogger<SetupController> logger) : ControllerBase
{
    /// <summary>
    /// Gets the channels, the people and what happened lately.
    /// </summary>
    /// <returns>The state of the setup.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<SetupDto> GetSetup()
    {
        var (connections, activity, waiting, reserved, defaults, address) = store.Read(s => (
            s.Connections.ToLookup(c => c.UserId), s.Activity.Take(30).ToList(), s.Outbox.Count + s.Finished.Count, s.Reserved.ToHashSet(), s.Defaults ?? new Choices(), s.Address));
        return new SetupDto(
            [.. channels.All.Select(c => ToDto(c, store.Settings(c.Id), reserved.Contains(c.Id)))],
            [.. users.GetUsers().OrderBy(u => u.Username, StringComparer.CurrentCultureIgnoreCase).Select(u => new PersonSummaryDto(
                u.Id,
                u.Username,
                [.. connections[u.Id].Where(c => store.Settings(c.Channel) is not null).Select(c => new ConnectionDto(c.Channel, c.Name, c.Confirmed))]))],
            waiting,
            activity,
            defaults,
            Zones.All,
            address,
            ProfileDto.All);
    }

    /// <summary>
    /// Saves the address of the personal page to write under the messages.
    /// </summary>
    /// <param name="request">The address; empty for none.</param>
    /// <returns>What is wrong, if anything.</returns>
    [HttpPost("Address")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ResultDto> SaveAddress([FromBody] ValueDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var given = request.Value.Trim();
        if (given.Length > 0 && !ChannelHttp.IsSafeServer(given))
        {
            return new ResultDto("server");
        }

        store.Change(s => s.Address = given.Length == 0 ? null : new Uri(given));
        return new ResultDto(null);
    }

    /// <summary>
    /// Saves what is told to those who have not chosen yet.
    /// </summary>
    /// <param name="choices">The choices.</param>
    /// <returns>What is wrong, if anything.</returns>
    [HttpPost("Defaults")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ResultDto> SaveDefaults([FromBody] Choices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (!choices.IsValid(channels.All.Select(c => c.Id)))
        {
            return BadRequest();
        }

        if (choices.FindProblem() is { } problem)
        {
            return new ResultDto(problem);
        }

        store.Change(s => s.Defaults = choices);
        courier.Reschedule();
        return new ResultDto(null);
    }

    /// <summary>
    /// Decides whether people connect to a channel by themselves. Those who already are stay connected.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="request">Whether only an administrator connects them.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Channels/{channel}/Reserve")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> ReserveChannel([FromRoute] string channel, [FromBody] ReserveDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (channels.Find(channel) is null)
        {
            return NotFound();
        }

        store.Change(s => _ = request.IsReserved ? s.Reserved.Add(channel) : s.Reserved.Remove(channel));
        if (request.IsReserved)
        {
            // Whoever had already asked for a code does not get in with it.
            await connector.CancelAsync(channel).ConfigureAwait(false);
        }

        return NoContent();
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

        var saved = store.Settings(channel);
        var (settings, problem) = request.Read(found.Fields, saved);
        if (problem is not null)
        {
            return new ResultDto(problem);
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
        List<Connection> old = [];
        if (found.Fields.Any(f => f.MovesPeople && !(f.IsSecret ? saved?.Name == settings.Name : FieldsDto.IsSame(f, saved, settings))))
        {
            // A chat belongs to its bot, and a topic to its server.
            store.Change(s =>
            {
                old = [.. s.Connections.Where(c => c.Channel == channel)];
                s.Connections.RemoveAll(c => c.Channel == channel);
            });
        }

        store.SetSettings(channel, settings);
        courier.RetryNow();
        if (saved is not null)
        {
            await connector.LeaveAsync(old, saved).ConfigureAwait(false);
            if (found.Fields.Any(f => f.IsSecret && saved[f.Name] != settings[f.Name]))
            {
                await connector.LeaveAsync(found, saved).ConfigureAwait(false);
            }
        }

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
        var (saved, old) = (store.Settings(channel), store.Read(s => s.Connections.Where(c => c.Channel == channel).ToList()));
        store.SetSettings(channel, null);
        store.Change(s => s.Remove(channel));
        await TidyUpAsync(channel, saved, old).ConfigureAwait(false);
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

        var used = channels.All.Select(c => (c.Id, Settings: store.Settings(c.Id), Old: store.Read(s => s.Connections.Where(o => o.Channel == c.Id).ToList()))).ToList();
        store.Clear();
        await recognition.ForgetAsync().ConfigureAwait(false); // or it would go on writing in the folder that is being emptied
        sources.CleanUp(TimeSpan.Zero);
        await Task.WhenAll(used.Select(u => TidyUpAsync(u.Id, u.Settings, u.Old))).ConfigureAwait(false);
        return NoContent();
    }

    private async Task TidyUpAsync(string channel, ChannelSettings? saved, List<Connection> old)
    {
        if (saved is not null && channels.Find(channel) is { } found)
        {
            await connector.LeaveAsync(old, saved).ConfigureAwait(false);
            await connector.LeaveAsync(found, saved).ConfigureAwait(false);
        }
    }

    private static ChannelDto ToDto(IChannel channel, ChannelSettings? settings, bool isReserved) => new(
        channel.Id,
        settings is not null,
        settings?.Name ?? string.Empty,
        channel.IsForAdmin,
        isReserved,
        channel.ConnectBy.ToString(),
        [.. channel.Fields.Select(f => FieldDto.From(f, settings))],
        channel.PersonField is { } p ? FieldDto.From(p) : null);
}

/// <summary>How far the setup has come.</summary>
/// <param name="Channels">The channels.</param>
/// <param name="People">The Jellyfin users.</param>
/// <param name="Waiting">How many stories and messages are waiting.</param>
/// <param name="Activity">What happened lately, newest first.</param>
/// <param name="Defaults">What is told to those who have not chosen yet.</param>
/// <param name="Zones">The time zones this server knows.</param>
/// <param name="Address">The address of the personal page under the messages; null for none.</param>
/// <param name="Profiles">The profiles, spelled out.</param>
public record SetupDto(IReadOnlyList<ChannelDto> Channels, IReadOnlyList<PersonSummaryDto> People, int Waiting, IReadOnlyList<Happening> Activity, Choices Defaults, IReadOnlyList<string> Zones, Uri? Address, IReadOnlyList<ProfileDto> Profiles);

/// <summary>Who connects people to a channel.</summary>
/// <param name="IsReserved">Only an administrator.</param>
public record ReserveDto(bool IsReserved);

/// <summary>A channel.</summary>
/// <param name="Id">The ID.</param>
/// <param name="IsReady">The admin set it up.</param>
/// <param name="Name">The name to show, such as the name of the bot.</param>
/// <param name="IsForAdmin">Only an administrator can ever connect people.</param>
/// <param name="IsReserved">The admin decided that only an administrator connects people.</param>
/// <param name="ConnectBy">How a person connects: Address, Code or Start.</param>
/// <param name="Fields">What the admin fills in.</param>
/// <param name="PersonField">What the person fills in.</param>
public record ChannelDto(string Id, bool IsReady, string Name, bool IsForAdmin, bool IsReserved, string ConnectBy, IReadOnlyList<FieldDto> Fields, FieldDto? PersonField);

/// <summary>Something to fill in.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type of the input.</param>
/// <param name="IsRequired">It cannot be empty.</param>
/// <param name="IsAdvanced">Few people need it.</param>
/// <param name="Value">What it contains; always empty for a secret.</param>
/// <param name="IsSecret">It never comes out.</param>
/// <param name="IsSaved">There is a saved secret.</param>
/// <param name="MovesPeople">Changing it disconnects everybody.</param>
/// <param name="Options">What can be chosen.</param>
public record FieldDto(string Name, string Type, bool IsRequired, bool IsAdvanced, string Value, bool IsSecret, bool IsSaved, bool MovesPeople, IReadOnlyList<string> Options)
{
    /// <summary>
    /// Describes a field.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="settings">What is saved, for the fields of the admin.</param>
    /// <returns>The field, without its content when it is a secret.</returns>
    internal static FieldDto From(ChannelField field, ChannelSettings? settings = null) => new(
        field.Name,
        field.Type,
        field.IsRequired,
        field.IsAdvanced,
        field.IsSecret ? string.Empty : settings?[field.Name] ?? field.Default,
        field.IsSecret,
        field.IsSecret && settings?[field.Name].Length > 0,
        field.MovesPeople,
        field.Options);
}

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

    /// <summary>
    /// Tells whether two settings have the same value in a field. The address of a server works with or without the last slash.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="saved">What is saved, if anything.</param>
    /// <param name="settings">What was written now.</param>
    /// <returns>Whether they do.</returns>
    internal static bool IsSame(ChannelField field, ChannelSettings? saved, ChannelSettings settings) => saved?[field.Name].TrimEnd('/') == settings[field.Name].TrimEnd('/');

    /// <summary>
    /// Turns what was written into settings.
    /// </summary>
    /// <param name="fields">The fields of the form.</param>
    /// <param name="saved">What is saved, if anything.</param>
    /// <returns>The settings, not checked with the service yet; and what is wrong, if anything.</returns>
    internal (ChannelSettings Settings, string? Problem) Read(IReadOnlyList<ChannelField> fields, ChannelSettings? saved)
    {
        var settings = new ChannelSettings();
        foreach (var field in fields)
        {
            var given = Values.GetValueOrDefault(field.Name)?.Trim();

            // Empty means "as it is" for a secret, "nothing" for a long text and "as at the beginning" for everything else.
            var value = given?.Length > 0 || (given is not null && field is { Type: "textarea", IsSecret: false }) ? given : !field.IsSecret ? field.Default : field.IsPlace ? saved?[field.Name] ?? string.Empty : string.Empty;

            // A complete address is kept as it is.
            settings.Values[field.Name] = field is { Type: "url", IsSecret: false } ? value.TrimEnd('/') : value;
            if (field.Type == "url" && value.Length > 0 && !ChannelHttp.IsSafeServer(value))
            {
                return (settings, "server");
            }
        }

        // An empty key means "the one you have", but only for the very server it was saved with.
        var isSamePlace = fields.Where(f => f.IsPlace).All(f => IsSame(f, saved, settings));
        foreach (var field in fields.Where(f => f.IsSecret && settings[f.Name].Length == 0 && saved?[f.Name].Length > 0))
        {
            if (isSamePlace)
            {
                settings.Values[field.Name] = saved![field.Name];
            }
            else if (field.IsRequired || (field.With is { } other && settings[other].Length > 0))
            {
                return (settings, "again");
            }

            // Otherwise empty means none: the new server may not ask for a key.
        }

        return (settings, fields.Any(f => f.IsRequired && settings[f.Name].Length == 0) ? "empty" : null);
    }
}

/// <summary>How an action went.</summary>
/// <param name="Problem">The last part of the key of the text that explains the problem; null when it went well.</param>
/// <param name="Name">The name to show.</param>
/// <param name="Field">The field with the problem, if it is about one.</param>
public record ResultDto(string? Problem, string? Name = null, string? Field = null);
