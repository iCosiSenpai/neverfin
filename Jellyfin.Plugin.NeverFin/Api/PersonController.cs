using System.Globalization;
using System.Net.Mime;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Web;
using Jellyfin.Plugin.NeverFin.Writing;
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
    /// <summary>What is said to who asks for too many things at once.</summary>
    private const string TooMany = "crowd";
    private const string TooOften = "often";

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
            s.Activity.Where(a => a.UserId == _userId).ToList()));
        var asker = GetAsker();
        return new PersonDto(
            _user.Name,
            preferences.Language,
            choices,
            preferences.Choices is not null,
            Zones.All,
            _services.Localizer.Languages,
            [.. _services.Channels.All.Where(c => _services.Store.Settings(c.Id) is not null && (MayConnect(c, asker) || connections.ContainsKey(c.Id))).Select(c => ToDto(c, _services.Store.Settings(c.Id)!, connections.GetValueOrDefault(c.Id)))],
            [.. activity.Where(IsShown()).Take(10).Select(a => a with { ItemId = null, About = null })],
            GetSeries(),
            ProfileDto.All,
            !_user.IsRestricted)
        {
            Id = _userId,
            IsAdmin = _user.IsAdmin,

            // Until 0.11.4 it was over only when somebody said so at the end: who was at no step and gets messages had got there.
            IsSetUp = preferences.IsSetUp || (preferences.Step is null && connections.Values.Any(c => c.Confirmed)),
            Step = preferences.Step,
            LacksAi = _user.IsAdmin && !Narrator.IsOnIn(_services.Store),
            PageLanguage = new[] { preferences.Language, Plugin.Instance?.Configuration.Language }.FirstOrDefault(l => l is not (null or "auto")),
        };
    }

    /// <summary>
    /// Gets the address of the page, drawn so that a phone can open it.
    /// </summary>
    /// <param name="at">The address the reader uses, for when the admin gave none.</param>
    /// <returns>The address, or nothing when there is none that a phone can open.</returns>
    [HttpGet("App")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult<AppDto> GetApp([FromQuery] string? at)
    {
        var address = _services.Store.Read(s => s.Address) ?? (at is { Length: <= 300 } && ChannelHttp.IsSafeServer(at) ? new Uri(at) : null);
        if (address is null || address.IsLoopback)
        {
            // From the phone "localhost" is the phone itself.
            return NoContent();
        }

        // It opens where the way to install it is.
        address = new UriBuilder(address) { Fragment = "app" }.Uri;
        return new AppDto(address, QrCode.Draw(address));
    }

    /// <summary>
    /// Looks for an anime to follow, by title.
    /// </summary>
    /// <param name="title">What they wrote.</param>
    /// <param name="language">The language of the page.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What AniList has, the closest first.</returns>
    [HttpGet("Series/Search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FoundDto>> Search([FromQuery] string title, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        // Parental control does not know what is out there.
        if (_user.IsRestricted)
        {
            return NotFound();
        }

        if (title?.Trim() is not { Length: > 1 and <= 100 } asked)
        {
            return new FoundDto(null, []);
        }

        using var place = _services.Crowd.Enter(_userId);
        if (place is null)
        {
            return new FoundDto(TooMany, []);
        }

        if (!_services.Crowd.MayAsk(_userId))
        {
            return new FoundDto(TooOften, []);
        }

        try
        {
            var spoken = _services.Localizer.Choose(language, _services.Library.Language);
            var found = await _services.Sources.SearchAsync(asked, cancellationToken).ConfigureAwait(false);
            return new FoundDto(null, [.. found.Select(a => new AnimeDto(a.Id, a.DisplayTitle, MessageWriter.FormatOf(a, k => _services.Localizer.Get(spoken, "message." + k)), a.StartDate?.Year))]);
        }
        catch (SourceException)
        {
            return new FoundDto("sources", []);
        }
    }

    /// <summary>
    /// Follows an anime that was not finished here.
    /// </summary>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>All of theirs, as they are now.</returns>
    [HttpPost("Series/{anime:int}/Add")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SeriesListDto>> Add([FromRoute] int anime, CancellationToken cancellationToken)
    {
        if (_user.IsRestricted)
        {
            return NotFound();
        }

        using var place = _services.Crowd.Enter(_userId);
        if (place is null)
        {
            return new SeriesListDto(TooMany, 0, []);
        }

        if (!_services.Crowd.MayAsk(_userId))
        {
            return new SeriesListDto(TooOften, 0, []);
        }

        try
        {
            return await _services.Shelf.AddAsync(_userId, anime, cancellationToken).ConfigureAwait(false) switch
            {
                Shelf.Outcome.Added => new SeriesListDto(null, 1, GetSeries()),
                Shelf.Outcome.Full => new SeriesListDto("full", 0, []),
                _ => NotFound(),
            };
        }
        catch (SourceException)
        {
            return new SeriesListDto("sources", 0, []);
        }
    }

    /// <summary>
    /// Follows what they had finished in this library before NeverFin came.
    /// </summary>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>All of theirs, as they are now.</returns>
    [HttpPost("Series/Earlier")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<SeriesListDto>> AddEarlier(CancellationToken cancellationToken)
    {
        using var place = _services.Crowd.Enter(_userId);
        if (place is null)
        {
            return new SeriesListDto(TooMany, 0, []);
        }

        try
        {
            var (added, left, unclear) = await _services.Shelf.AddEarlierAsync(_userId, cancellationToken).ConfigureAwait(false);
            return new SeriesListDto(null, added, GetSeries()) { Left = left, Unclear = unclear };
        }
        catch (SourceException)
        {
            return new SeriesListDto("sources", 0, []);
        }
    }

    /// <summary>
    /// Tells what comes after a series, without waiting for a message.
    /// </summary>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="language">The language of the page.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What there is to say today.</returns>
    [HttpGet("Series/{anime:int}/Next")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<NextDto>> GetNext([FromRoute] int anime, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        if (_services.Store.Read(s => s.Series.Find(x => x.UserId == _userId && x.Anime == anime)) is not { } series || _services.Library.IsHidden(_user, series))
        {
            return NotFound();
        }

        using var place = _services.Crowd.Enter(_userId);
        if (place is null)
        {
            return new NextDto(TooMany, null);
        }

        try
        {
            var message = await _services.Courier.DescribeAsync(series, _services.Localizer.Choose(language, _services.Library.Language), cancellationToken).ConfigureAwait(false);
            return new NextDto(message is null ? "noshow" : null, message);
        }
        catch (SourceException)
        {
            return new NextDto("sources", null);
        }
    }

    /// <summary>
    /// Shows what some choices look like before they are saved.
    /// </summary>
    /// <param name="request">The choices.</param>
    /// <param name="language">The language of the page.</param>
    /// <returns>The messages, about a story that does not exist.</returns>
    [HttpPost("Preview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ShowcaseDto> Preview([FromBody] ChoicesDto request, [FromQuery] string? language)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Choices?.IsValid(_services.Channels.All.Select(c => c.Id)) != true)
        {
            return BadRequest();
        }

        var (end, news) = _services.Showcase.Write(request.Choices, _services.Localizer.Choose(language, _services.Library.Language), DateTimeOffset.UtcNow);
        return new ShowcaseDto(end, news);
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
        // Read now: when the code comes back this request is long over.
        var asker = GetAsker();
        return _services.Channels.Find(channel) is { } found && MayConnect(found, asker)
            ? ToDto(await _services.Connector.StartAsync(_userId, found, request.Value, () => MayConnect(found, asker), asker, cancellationToken).ConfigureAwait(false))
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
    /// Takes note of how far they are with the first setup, or begins it again.
    /// </summary>
    /// <param name="request">How far.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("SetUp")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult SaveSetUp([FromBody] SetUpDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Step is { Length: 0 or > 20 } || request.Step?.All(char.IsAsciiLetterLower) is false)
        {
            return BadRequest();
        }

        // Once it is over no step opens it again: another page may still be at one. Only asking for it from the start does.
        Change(p => p with { IsSetUp = request.IsDone || (p.IsSetUp && request.Step is not null), Step = request.IsDone || p.IsSetUp ? null : request.Step });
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
    /// Tells what the person may read about what happened: the limits can come after it did.
    /// </summary>
    private Func<Happening, bool> IsShown()
    {
        if (!_user.IsRestricted)
        {
            return _ => true;
        }

        // What happened has the name of the season, and news the one of the series.
        var hidden = _services.Store.Read(s => s.Series.Where(x => x.UserId == _userId).ToList())
            .Where(x => _services.Library.IsHidden(_user, x))
            .SelectMany(x => new[] { x.Title, $"{x.Title} S{x.Season}" }).ToHashSet();
        return a => !hidden.Contains(a.Title) && ((a.About ?? a.ItemId) is not { } item || _services.Library.CanSee(_userId, item));
    }

    /// <summary>
    /// Gets their stories. The seasons of one story are one line: whatever they say about it is about all of them.
    /// </summary>
    private List<SeriesDto> GetSeries()
    {
        var silence = _services.Channels.Usable(_services.Store, _userId).Count == 0 ? "nowhere"
            : _services.Store.Read(s => s.ChoicesOf(_userId)).Where(Choices.News) == Choices.Nowhere ? "unwanted" : null;
        var mine = _services.Store.Read(s => s.Series.Where(x => x.UserId == _userId).ToList())
            .Where(x => !_services.Library.IsHidden(_user, x))
            .OrderByDescending(x => x.IsFollowed)
            .ThenByDescending(x => x.At);

        // What was added by hand was not watched here: once it is not followed there is nothing to list.
        return [.. Series.ByStory([.. mine]).Where(x => x.Any(one => !one.IsAdded || one.IsFollowed)).Select(x => SeriesDto.From(x, silence, x[0].ItemId is { } item ? _services.Library.Picture(item) : null))];
    }

    /// <summary>
    /// Decides who the request is about.
    /// </summary>
    /// <returns>The person, or null.</returns>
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
    /// <param name="asker">Who is asking; empty with an API key.</param>
    /// <returns>True when they may.</returns>
    private protected abstract bool MayConnect(IChannel channel, Guid asker);

    /// <summary>Tells whether somebody looks after the server, now: a code can take ten minutes to come back.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>True when they do.</returns>
    private protected bool IsAdmin(Guid userId) => _services.Library.GetUser(userId)?.IsAdmin == true;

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
/// <param name="Sources">Looks for anime.</param>
/// <param name="Shelf">Adds series.</param>
/// <param name="Showcase">Shows what some choices look like.</param>
public sealed record PersonServices(
    Store Store, ChannelList Channels, Connector Connector, ILibrary Library, Localizer Localizer, Courier Courier, AnimeSources Sources, Shelf Shelf, Showcase Showcase, Crowd Crowd);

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
    private protected override bool MayConnect(IChannel channel, Guid asker) => IsAdmin(asker) || (!channel.IsForAdmin && !IsReserved(channel));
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
    private protected override bool MayConnect(IChannel channel, Guid asker) => asker == default || IsAdmin(asker);
}

/// <summary>A person, for their page.</summary>
/// <param name="Name">The name.</param>
/// <param name="Language">"auto" or the language they chose.</param>
/// <param name="Choices">What they want to be told, where and when.</param>
/// <param name="IsChosen">They chose it; otherwise it comes from the admin.</param>
/// <param name="Zones">The time zones this server knows.</param>
/// <param name="Languages">The available languages.</param>
/// <param name="Channels">The channels the admin set up.</param>
/// <param name="Activity">What they were told lately, newest first.</param>
/// <param name="Series">What they finished, first what they follow and then newest first.</param>
/// <param name="Profiles">The profiles, spelled out: they can start from one and change it.</param>
/// <param name="MaySearch">They can look for any anime: parental control hides nothing from them.</param>
public record PersonDto(
    string Name, string Language, Choices Choices, bool IsChosen, IReadOnlyList<string> Zones, IReadOnlyList<string> Languages, IReadOnlyList<PersonChannelDto> Channels, IReadOnlyList<Happening> Activity, IReadOnlyList<SeriesDto> Series, IReadOnlyList<ProfileDto> Profiles, bool MaySearch)
{
    /// <summary>Gets their ID.</summary>
    public Guid Id { get; init; }

    /// <summary>Gets a value indicating whether they look after the server.</summary>
    public bool IsAdmin { get; init; }

    /// <summary>Gets a value indicating whether the first setup was shown already.</summary>
    public bool IsSetUp { get; init; }

    /// <summary>Gets the step of the first setup they are at; null when they are at none.</summary>
    public string? Step { get; init; }

    /// <summary>Gets a value indicating whether they could set up an AI, and none writes.</summary>
    public bool LacksAi { get; init; }

    /// <summary>Gets the language somebody chose, first of all this person; null to follow the browser.</summary>
    public string? PageLanguage { get; init; }
}

/// <summary>Where the page is, for a phone.</summary>
/// <param name="Url">The address.</param>
/// <param name="Qr">The same, as rows of 0 and 1.</param>
public record AppDto(Uri Url, IReadOnlyList<string> Qr);

/// <summary>How far somebody is with the first setup.</summary>
/// <param name="IsDone">It was shown to the end, or skipped.</param>
/// <param name="Step">The step they are at, as the page calls it; null with the other one false to begin again.</param>
public record SetUpDto(bool IsDone, string? Step = null);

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

/// <summary>A story someone finished a season of, or follows.</summary>
/// <param name="Anime">The season that was finished last, or the one that is followed, on AniList.</param>
/// <param name="Ids">All the seasons and the films.</param>
/// <param name="Title">Its title.</param>
/// <param name="Seasons">The seasons of the same title.</param>
/// <param name="Others">The titles of the films and of the other seasons.</param>
/// <param name="HasBook">It comes from a book.</param>
/// <param name="Marks">What they said about it: follow, read, skip.</param>
/// <param name="Silence">The last part of the key of the text that says why following it brings nothing; null when news can reach them.</param>
/// <param name="Picture">The item of the library with its picture; null when there is none.</param>
public record SeriesDto(
    int Anime, IReadOnlyList<int> Ids, string Title, IReadOnlyList<int> Seasons, IReadOnlyList<string> Others, bool HasBook, IReadOnlyList<string> Marks, string? Silence, Guid? Picture)
{
    /// <summary>
    /// Describes a story.
    /// </summary>
    /// <param name="story">Its seasons and films, the one that counts first.</param>
    /// <param name="silence">Why news would not reach them.</param>
    /// <param name="picture">The item with its picture.</param>
    /// <returns>What the page shows.</returns>
    internal static SeriesDto From(IReadOnlyList<Series> story, string? silence, Guid? picture)
    {
        var one = story[0];
        return new(
            one.Anime,
            [.. story.SelectMany(s => s.Linked.Prepend(s.Anime)).Distinct()],
            one.Title,
            [.. story.Where(s => s.Title == one.Title).Select(s => s.Season).OfType<int>().Distinct().Order()],
            [.. story.Where(s => s.Title != one.Title).OrderBy(s => s.At).Select(s => s.Title).Distinct()],
            one.Books.Count > 0,
            [.. one.Marks],
            silence,
            picture);
    }
}

/// <summary>Their series after some were added.</summary>
/// <param name="Problem">What is wrong, if anything.</param>
/// <param name="Added">How many seasons and films were added.</param>
/// <param name="Series">All of theirs.</param>
public record SeriesListDto(string? Problem, int Added, IReadOnlyList<SeriesDto> Series)
{
    /// <summary>Gets how many were not looked at yet.</summary>
    public int Left { get; init; }

    /// <summary>Gets the titles that nobody can tell which season they are.</summary>
    public IReadOnlyList<string> Unclear { get; init; } = [];
}

/// <summary>What a search found.</summary>
/// <param name="Problem">What is wrong, if anything.</param>
/// <param name="Anime">The anime, the closest first.</param>
public record FoundDto(string? Problem, IReadOnlyList<AnimeDto> Anime);

/// <summary>An anime.</summary>
/// <param name="Id">Its ID on AniList.</param>
/// <param name="Title">Its title.</param>
/// <param name="Kind">What it is, in words.</param>
/// <param name="Year">When it came out, or will.</param>
public record AnimeDto(int Id, string Title, string? Kind, int? Year);

/// <summary>What comes after a series.</summary>
/// <param name="Problem">What is wrong, if anything.</param>
/// <param name="Message">What there is to say.</param>
public record NextDto(string? Problem, Message? Message);

/// <summary>What some choices look like.</summary>
/// <param name="End">The message at the end of a season; null when none would arrive.</param>
/// <param name="News">The message with news about a series; null when none would arrive.</param>
public record ShowcaseDto(Message? End, Message? News);

/// <summary>A profile.</summary>
/// <param name="Id">Its name.</param>
/// <param name="Choices">What it means, choice by choice.</param>
public record ProfileDto(string Id, Choices Choices)
{
    /// <summary>Gets the profiles that can be spelled out.</summary>
    internal static IReadOnlyList<ProfileDto> All { get; } = [.. Choices.Profiles.Where(p => p != Choices.Custom).Select(p => new ProfileDto(p, Choices.SpellOut(p)))];
}

/// <summary>A button of a series.</summary>
/// <param name="Mark">follow, read or skip.</param>
/// <param name="IsOn">Whether it is pressed from now on.</param>
public record MarkDto(string Mark, bool IsOn);

/// <summary>What a person wants to be told.</summary>
/// <param name="Choices">The choices; null to follow the admin.</param>
public record ChoicesDto(Choices? Choices);
