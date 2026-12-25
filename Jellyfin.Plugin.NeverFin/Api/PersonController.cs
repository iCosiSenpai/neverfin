using System.Globalization;
using System.Net.Mime;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Web;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// What can be done for one person. Who that person is, and who may do it, is decided by the two classes below.
/// </summary>
/// <param name="services">What it works with.</param>
[ApiController]
[RequestSizeLimit(64 * 1024)]
[Produces(MediaTypeNames.Application.Json)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class PersonController(PersonServices services) : ControllerBase, IActionFilter
{
    private readonly PersonServices _services = services;
    private Guid _userId;
    private LibraryUser _user = null!;

    /// <summary>
    /// Finds the person before every action, so that no action can forget to.
    /// </summary>
    /// <param name="context">The request.</param>
    [NonAction]
    public void OnActionExecuting(ActionExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (GetPerson() is { } id && id != Guid.Empty && _services.Library.GetUser(id) is { } user)
        {
            (_userId, _user) = (id, user);
        }
        else
        {
            context.Result = NotFound();
        }
    }

    /// <inheritdoc />
    [NonAction]
    public void OnActionExecuted(ActionExecutedContext context)
    {
    }

    /// <summary>
    /// Gets where the messages of the person go, what they chose and what they were told lately.
    /// </summary>
    /// <returns>The person.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PersonDto> GetPage()
    {
        var (connections, preferences, choices, activity) = _services.Store.Read(s => (
            s.Connections.Where(c => c.UserId == _userId).ToDictionary(c => c.Channel),
            s.People.GetValueOrDefault(_userId) ?? new Preferences(),
            s.ChoicesOf(_userId),
            s.Activity.Where(a => a.UserId == _userId).Take(10).Select(a => a with { ItemId = null }).ToList()));
        return new PersonDto(
            _user.Name,
            preferences.Language,
            choices,
            preferences.Choices is not null,
            Zones.All,
            _services.Localizer.Choose(Plugin.Instance?.Configuration.Language, _services.Library.Language),
            _services.Localizer.Languages,
            [.. _services.Channels.All.Where(c => _services.Store.Settings(c.Id) is not null && (MayConnect(c) || connections.ContainsKey(c.Id))).Select(c => ToDto(c, _services.Store.Settings(c.Id)!, connections.GetValueOrDefault(c.Id)))],
            activity,
            GetSeries());
    }

    /// <summary>
    /// Changes what the person says about a series, which may change what they said about its other seasons.
    /// </summary>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="request">The button they pressed.</param>
    /// <returns>All of theirs, as they are now.</returns>
    [HttpPost("Series/{anime:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<IReadOnlyList<SeriesDto>> Mark([FromRoute] int anime, [FromBody] MarkDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Series.IsMark(request.Mark))
        {
            return BadRequest();
        }

        return _services.Store.Press(_userId, anime, request.Mark, request.IsOn) is null ? NotFound() : Ok(GetSeries());
    }

    /// <summary>
    /// Starts connecting the person to a channel.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="request">What the person wrote, if the channel asks for something.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What to do next.</returns>
    [HttpPost("Channels/{channel}/Connect")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AttemptDto>> Connect([FromRoute] string channel, [FromBody] ValueDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _services.Channels.Find(channel) is { } found && MayConnect(found)
            ? ToDto(await _services.Connector.StartAsync(_userId, found, request.Value, () => MayConnect(found), GetAsker(), cancellationToken).ConfigureAwait(false))
            : NotFound();
    }

    /// <summary>
    /// Tells where the latest attempt stands.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The attempt.</returns>
    [HttpGet("Channels/{channel}/Connect")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<AttemptDto> GetAttempt([FromRoute] string channel)
        => _services.Channels.Find(channel) is { } found ? ToDto(_services.Connector.Find(_userId, found, GetAsker())) : NotFound();

    /// <summary>
    /// Checks the code the person received.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="request">The code.</param>
    /// <returns>The attempt.</returns>
    [HttpPost("Channels/{channel}/Code")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AttemptDto>> CheckCode([FromRoute] string channel, [FromBody] ValueDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _services.Channels.Find(channel) is { } found ? ToDto(await _services.Connector.ConfirmAsync(_userId, found, request.Value).ConfigureAwait(false)) : NotFound();
    }

    /// <summary>
    /// Sends a test message.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What went wrong, if anything.</returns>
    [HttpPost("Channels/{channel}/Test")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ResultDto>> Test([FromRoute] string channel, CancellationToken cancellationToken)
        => _services.Channels.Find(channel) is { } found
            ? new ResultDto(await _services.Connector.TestAsync(_userId, found, cancellationToken).ConfigureAwait(false))
            : NotFound();

    /// <summary>
    /// Notes that the test message arrived.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Channels/{channel}/Arrived")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Arrived([FromRoute] string channel)
    {
        _services.Store.Change(s => s.Confirm(_userId, channel));
        return NoContent();
    }

    /// <summary>
    /// Stops writing to the person on a channel.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Channels/{channel}/Disconnect")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Disconnect([FromRoute] string channel)
    {
        var old = _services.Store.Read(s => s.Connections.Where(c => c.UserId == _userId && c.Channel == channel).ToList());
        await _services.Connector.CancelAsync(_userId).ConfigureAwait(false);
        _services.Store.Change(s => s.Disconnect(_userId, channel));
        await _services.Connector.LeaveAsync(old).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Saves what the person chose.
    /// </summary>
    /// <param name="settings">The choices.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Settings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult SaveSettings([FromBody] SettingsDto settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Language != "auto" && !_services.Localizer.Languages.Contains(settings.Language))
        {
            return BadRequest();
        }

        Change(p => p with { Language = settings.Language });
        return NoContent();
    }

    /// <summary>
    /// Saves what they want to be told, where and when.
    /// </summary>
    /// <param name="request">The choices.</param>
    /// <returns>What is wrong, if anything.</returns>
    [HttpPost("Choices")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ResultDto> SaveChoices([FromBody] ChoicesDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Choices?.IsValid(_services.Channels.All.Select(c => c.Id)) == false)
        {
            return BadRequest();
        }

        if (request.Choices?.FindProblem() is { } problem)
        {
            return new ResultDto(problem);
        }

        Change(p => p with { Choices = request.Choices });
        _services.Courier.Reschedule();
        return new ResultDto(null);
    }

    /// <summary>
    /// Forgets everything about the person.
    /// </summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Forget")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Forget()
    {
        var old = _services.Store.Read(s => s.Connections.Where(c => c.UserId == _userId).ToList());
        await _services.Connector.CancelAsync(_userId).ConfigureAwait(false);
        _services.Store.Forget(_userId, _user.Name);
        await _services.Connector.LeaveAsync(old).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Decides who the request is about.
    /// </summary>
    /// <returns>The person, or null.</returns>
    private List<SeriesDto> GetSeries()
    {
        var silence = _services.Channels.Usable(_services.Store, _userId).Count == 0 ? "nowhere"
            : _services.Store.Read(s => s.ChoicesOf(_userId)).Where(Choices.News) == Choices.Nowhere ? "unwanted" : null;
        return _services.Store.Read(s => s.Series.Where(x => x.UserId == _userId)
            .OrderByDescending(x => x.IsFollowed).ThenByDescending(x => x.At).Select(x => SeriesDto.From(x, silence)).ToList());
    }

    private protected abstract Guid? GetPerson();

    /// <summary>
    /// Gets who is asking, also when it is for somebody else.
    /// </summary>
    /// <returns>The user; empty with an API key.</returns>
    private protected Guid GetAsker() => Guid.TryParse(User.FindFirst(MeController.UserClaim)?.Value, CultureInfo.InvariantCulture, out var id) ? id : default;

    /// <summary>
    /// Tells whether whoever is asking may write the address of a person on a channel.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>True when they may.</returns>
    private protected abstract bool MayConnect(IChannel channel);

    private void Change(Func<Preferences, Preferences> change) => _services.Store.Change(s => s.People[_userId] = change(s.People.GetValueOrDefault(_userId) ?? new Preferences()));

    /// <summary>
    /// Tells whether the admin keeps a channel for the people they connect themselves.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>True when they do.</returns>
    private protected bool IsReserved(IChannel channel) => _services.Store.Read(s => s.Reserved.Contains(channel.Id));

    private static AttemptDto ToDto(ConnectionStatus status) => new(
        status.State,
        status.ExpiresAt is { } expires ? Math.Max(0, (int)(expires - DateTimeOffset.UtcNow).TotalSeconds) : 0,
        status.Problem,
        status.Url,
        status.Url is { } url ? QrCode.Draw(url) : null,
        status.Address);

    private static PersonChannelDto ToDto(IChannel channel, ChannelSettings settings, Connection? connection) => new(
        channel.Id,
        channel.IsForAdmin ? string.Empty : settings.Name, // the address of a server they have nothing to do with
        channel.ConnectBy.ToString(),
        channel.PersonField is { } p ? FieldDto.From(p) : null,
        connection is null ? null : new ConnectionDto(channel.Id, connection.Name, connection.Confirmed),
        connection is not null && channel.Subscribe(settings, connection.Address) is { } subscription
            ? new SubscriptionDto(subscription.App, QrCode.Draw(subscription.App), subscription.Server, subscription.Topic)
            : null);
}

/// <summary>What <see cref="PersonController"/> works with.</summary>
/// <param name="Store">Keeps everything.</param>
/// <param name="Channels">The channels.</param>
/// <param name="Connector">Connects people.</param>
/// <param name="Library">Knows the users.</param>
/// <param name="Localizer">The texts.</param>
/// <param name="Courier">Delivers the messages.</param>
public sealed record PersonServices(Store Store, ChannelList Channels, Connector Connector, ILibrary Library, Localizer Localizer, Courier Courier);

/// <summary>
/// The endpoints of the personal page. The person is always the one who is signed in: there is no way to name another.
/// </summary>
/// <param name="services">What it works with.</param>
/// <param name="screens">Where the pages of Jellyfin come for a message.</param>
[Route("NeverFin/Me")]
[Authorize]
public sealed class MeController(PersonServices services, WebScreens screens) : PersonController(services)
{
    /// <summary>The claim where Jellyfin writes which browser or app is asking.</summary>
    internal const string DeviceClaim = "Jellyfin-DeviceId";

    /// <summary>The claim where Jellyfin writes who is signed in. An API key is nobody: it has an empty ID.</summary>
    internal const string UserClaim = "Jellyfin-UserId";

    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(25);

    /// <summary>
    /// Waits a little for the message about what was just watched in this browser. The answer comes when there is one.
    /// </summary>
    /// <param name="language">The language of the page.</param>
    /// <param name="cancellationToken">The page is gone.</param>
    /// <returns>The message; nothing when there is none yet, or 404 when there is no point in asking again.</returns>
    [HttpGet("Screen")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ScreenMessage>> GetScreen([FromQuery] string? language, CancellationToken cancellationToken)
    {
        if (!screens.IsOn || User.FindFirst(DeviceClaim)?.Value is not { Length: > 0 } device || GetPerson() is not { } person)
        {
            return NotFound();
        }

        return await screens.WaitAsync(person, device, language, _patience, cancellationToken).ConfigureAwait(false) is { } message ? message : NoContent();
    }

    /// <inheritdoc />
    private protected override Guid? GetPerson() => GetAsker() is var id && id != default ? id : null;

    /// <inheritdoc />
    private protected override bool MayConnect(IChannel channel) => !channel.IsForAdmin && !IsReserved(channel);
}

/// <summary>
/// The same things, done by an administrator for someone else.
/// </summary>
/// <param name="services">What it works with.</param>
[Route("NeverFin/People/{userId:guid}")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class PeopleController(PersonServices services) : PersonController(services)
{
    /// <inheritdoc />
    private protected override Guid? GetPerson() => Guid.TryParse(RouteData.Values["userId"] as string, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <inheritdoc />
    private protected override bool MayConnect(IChannel channel) => true;
}

/// <summary>A person, for their page.</summary>
/// <param name="Name">The name.</param>
/// <param name="Language">"auto" or the language they chose.</param>
/// <param name="Choices">What they want to be told, where and when.</param>
/// <param name="IsChosen">They chose it; otherwise it comes from the admin.</param>
/// <param name="Zones">The time zones this server knows.</param>
/// <param name="DefaultLanguage">The language "auto" stands for, unless the channel knows better.</param>
/// <param name="Languages">The available languages.</param>
/// <param name="Channels">The channels the admin set up.</param>
/// <param name="Activity">What they were told lately, newest first.</param>
/// <param name="Series">What they finished, first what they follow and then newest first.</param>
public record PersonDto(
    string Name, string Language, Choices Choices, bool IsChosen, IReadOnlyList<string> Zones, string DefaultLanguage, IReadOnlyList<string> Languages, IReadOnlyList<PersonChannelDto> Channels, IReadOnlyList<Happening> Activity, IReadOnlyList<SeriesDto> Series);

/// <summary>A channel, as one person sees it.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Name">The name of the service, such as the name of the bot.</param>
/// <param name="ConnectBy">How to connect: Address, Code or Start.</param>
/// <param name="Field">What to fill in.</param>
/// <param name="Connection">Where the messages go; null when it is not connected.</param>
/// <param name="Subscription">What to follow in the app of the channel.</param>
public record PersonChannelDto(string Id, string Name, string ConnectBy, FieldDto? Field, ConnectionDto? Connection, SubscriptionDto? Subscription);

/// <summary>What to follow in the app of a channel.</summary>
/// <param name="App">The address that opens the app.</param>
/// <param name="Qr">Its QR code.</param>
/// <param name="Server">The server, to write by hand.</param>
/// <param name="Topic">The topic, to write by hand.</param>
public record SubscriptionDto(Uri App, IReadOnlyList<string> Qr, string Server, string Topic);

/// <summary>Where connecting stands.</summary>
/// <param name="State">Waiting, Code, Connected, Expired or Failed.</param>
/// <param name="SecondsLeft">How long the code still works.</param>
/// <param name="Problem">The last part of the key of the text that explains the problem.</param>
/// <param name="Url">What to open on the phone; only when it was just created.</param>
/// <param name="Qr">Its QR code.</param>
/// <param name="Address">Where the code went.</param>
public record AttemptDto(string State, int SecondsLeft, string? Problem, Uri? Url, IReadOnlyList<string>? Qr, string? Address);

/// <summary>Something a person wrote. Not a record: those write their content wherever they are logged.</summary>
public sealed class ValueDto
{
    /// <summary>Gets the text.</summary>
    public string Value { get; init; } = string.Empty;
}

/// <summary>A series someone finished.</summary>
/// <param name="Anime">The anime on AniList.</param>
/// <param name="Title">The title.</param>
/// <param name="Season">The season; null for a film.</param>
/// <param name="HasBook">It comes from a book.</param>
/// <param name="Marks">What they said about it: follow, read, skip.</param>
/// <param name="Silence">The last part of the key of the text that says why following it brings nothing; null when news can reach them.</param>
public record SeriesDto(int Anime, string Title, int? Season, bool HasBook, IReadOnlyList<string> Marks, string? Silence)
{
    /// <summary>
    /// Describes a series.
    /// </summary>
    /// <param name="series">The series.</param>
    /// <param name="silence">Why news would not reach them.</param>
    /// <returns>What the page shows.</returns>
    internal static SeriesDto From(Series series, string? silence) => new(series.Anime, series.Title, series.Season, series.Books.Count > 0, [.. series.Marks], silence);
}

/// <summary>A button of a series.</summary>
/// <param name="Mark">follow, read or skip.</param>
/// <param name="IsOn">Whether it is pressed from now on.</param>
public record MarkDto(string Mark, bool IsOn);

/// <summary>What a person wants to be told.</summary>
/// <param name="Choices">The choices; null to follow the admin.</param>
public record ChoicesDto(Choices? Choices);
