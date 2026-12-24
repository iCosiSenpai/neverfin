using System.Net.Mime;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Telegram;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using QRCoder;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The endpoints of the guided setup. They act on other users, so they are for administrators only.
/// The token goes in and never comes out.
/// </summary>
[ApiController]
[Route("NeverFin/Setup")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public class SetupController(
    Store store,
    TelegramClient telegram,
    TelegramLinker linker,
    Courier courier,
    Localizer localizer,
    ILibrary library,
    IUserManager users) : ControllerBase
{
    /// <summary>
    /// Gets how far the setup has come, and what happened lately.
    /// </summary>
    /// <returns>The state of the setup.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<SetupDto> GetSetup()
    {
        var (links, activity, waiting) = store.Read(s => (s.Links.ToDictionary(l => l.UserId), s.Activity.Take(20).ToList(), s.Outbox.Count + s.Finished.Count));
        return new SetupDto(
            store.TelegramToken is not null,
            Plugin.Instance!.Configuration.TelegramBot,
            Plugin.Instance.Configuration.TelegramServer,
            [.. users.GetUsers().OrderBy(u => u.Username, StringComparer.CurrentCultureIgnoreCase).Select(u => links.TryGetValue(u.Id, out var link)
                ? new PersonDto(u.Id, u.Username, link.Name, link.Confirmed)
                : new PersonDto(u.Id, u.Username, null, false))],
            waiting,
            activity);
    }

    /// <summary>
    /// Checks a token with Telegram and saves it only when it works.
    /// </summary>
    /// <param name="request">The token and the address of the Bot API.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The name of the bot, or what is wrong.</returns>
    [HttpPost("Token")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ResultDto>> SaveToken([FromBody] TokenDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var token = request.Token.Trim();
        var server = string.IsNullOrWhiteSpace(request.Server) ? TelegramClient.DefaultServer : request.Server.Trim();
        if (!TelegramClient.LooksLikeToken(token))
        {
            return new ResultDto("shape");
        }

        if (!Uri.TryCreate(server, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http"))
        {
            return new ResultDto("server");
        }

        var configuration = Plugin.Instance!.Configuration;
        var previous = configuration.TelegramServer;
        configuration.TelegramServer = server;
        try
        {
            var bot = await telegram.GetMeAsync(token, cancellationToken).ConfigureAwait(false);
            await linker.CancelAsync().ConfigureAwait(false);
            if (configuration.TelegramBot != bot.Username)
            {
                // A chat belongs to the bot it was opened with.
                store.Change(s => s.Links.Clear());
            }

            configuration.TelegramBot = bot.Username ?? string.Empty;
            Plugin.Instance.SaveConfiguration();
            store.SetTelegramToken(token);
            courier.RetryNow();
            return new ResultDto(null, configuration.TelegramBot);
        }
        catch (TelegramException e)
        {
            configuration.TelegramServer = previous;
            return new ResultDto(Courier.Reason(e.Problem));
        }
    }

    /// <summary>
    /// Forgets the bot, the linked chats and the history.
    /// </summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Forget")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Forget()
    {
        await linker.CancelAsync().ConfigureAwait(false);
        store.SetTelegramToken(null);
        store.Change(s =>
        {
            s.Links.Clear();
            s.Finished.Clear();
            s.Outbox.Clear();
            s.Notified.Clear();
            s.Activity.Clear();
        });
        Plugin.Instance!.Configuration.TelegramBot = string.Empty;
        Plugin.Instance.Configuration.TelegramServer = TelegramClient.DefaultServer;
        Plugin.Instance.SaveConfiguration();
        return NoContent();
    }

    /// <summary>
    /// Creates a code that links a chat to a user.
    /// </summary>
    /// <param name="request">The user.</param>
    /// <returns>The address and the QR code to open it.</returns>
    [HttpPost("Link")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<LinkDto>> StartLink([FromBody] PersonRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var bot = Plugin.Instance!.Configuration.TelegramBot;
        if (store.TelegramToken is null || bot.Length == 0 || library.GetUser(request.UserId) is null)
        {
            return BadRequest();
        }

        return ToDto(await linker.StartAsync(request.UserId, bot).ConfigureAwait(false), true);
    }

    /// <summary>
    /// Tells whether the person pressed Start.
    /// </summary>
    /// <returns>The state of the link; "Expired" also when there is none, for example after a restart.</returns>
    [HttpGet("Link")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<LinkDto> GetLink()
        => linker.Current is { } attempt ? ToDto(attempt, false) : new LinkDto(Guid.Empty, nameof(LinkState.Expired), 0, null, null, null);

    /// <summary>
    /// Removes the chat of a user.
    /// </summary>
    /// <param name="request">The user.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Unlink")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Unlink([FromBody] PersonRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        store.Change(s =>
        {
            s.Links.RemoveAll(l => l.UserId == request.UserId);
            s.Outbox.RemoveAll(m => m.UserId == request.UserId);
        });
        return NoContent();
    }

    /// <summary>
    /// Sends a test message.
    /// </summary>
    /// <param name="request">The user.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What went wrong, if anything.</returns>
    [HttpPost("Test")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ResultDto>> SendTest([FromBody] PersonRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (store.TelegramToken is not { } token || store.Read(s => s.Links.FirstOrDefault(l => l.UserId == request.UserId)) is not { } link)
        {
            return BadRequest();
        }

        try
        {
            var language = localizer.Choose(Plugin.Instance!.Configuration.Language, link.Language, library.Language);
            await telegram.SendAsync(token, link.ChatId, TelegramFormat.Escape(localizer.Get(language, "telegram.test")), cancellationToken).ConfigureAwait(false);
            return new ResultDto(null);
        }
        catch (TelegramException e)
        {
            return new ResultDto(Courier.Reason(e.Problem));
        }
    }

    /// <summary>
    /// Remembers that the test message arrived.
    /// </summary>
    /// <param name="request">The user.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Confirm")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Confirm([FromBody] PersonRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        store.Change(s => s.Links = [.. s.Links.Select(l => l.UserId == request.UserId ? l with { Confirmed = true } : l)]);
        return NoContent();
    }

    private static LinkDto ToDto(LinkAttempt attempt, bool isNew)
        => new(
            attempt.UserId,
            attempt.State.ToString(),
            (int)Math.Max(0, (attempt.ExpiresAt - TimeProvider.System.GetUtcNow()).TotalSeconds),
            attempt.Problem is { } problem ? Courier.Reason(problem) : null,
            isNew ? attempt.Url : null,
            isNew ? Draw(attempt.Url) : null);

    /// <summary>
    /// Draws a QR code as rows of 0 and 1: the page paints them, so no HTML has to be trusted.
    /// </summary>
    private static string[] Draw(Uri url)
    {
        using var code = QRCodeGenerator.GenerateQrCode(url.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
        return [.. code.ModuleMatrix.Select(row => string.Concat(row.Cast<bool>().Select(dark => dark ? '1' : '0')))];
    }
}

/// <summary>How far the setup has come.</summary>
/// <param name="HasToken">A bot is set up.</param>
/// <param name="Bot">Its name, without the @.</param>
/// <param name="Server">The address of the Bot API.</param>
/// <param name="People">The Jellyfin users.</param>
/// <param name="Waiting">How many stories and messages are waiting.</param>
/// <param name="Activity">What happened lately, newest first.</param>
public record SetupDto(bool HasToken, string Bot, string Server, IReadOnlyList<PersonDto> People, int Waiting, IReadOnlyList<Happening> Activity);

/// <summary>A Jellyfin user.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Telegram">The name on Telegram, when linked.</param>
/// <param name="Confirmed">The test message arrived.</param>
public record PersonDto(Guid Id, string Name, string? Telegram, bool Confirmed);

/// <summary>A token to check.</summary>
/// <param name="Token">The token.</param>
/// <param name="Server">The address of the Bot API; empty for Telegram's own.</param>
public record TokenDto(string Token, string? Server);

/// <summary>A user to act on.</summary>
/// <param name="UserId">The ID.</param>
public record PersonRequest(Guid UserId);

/// <summary>How an action went.</summary>
/// <param name="Problem">The last part of the key of the text that explains the problem; null when it went well.</param>
/// <param name="Bot">The name of the bot.</param>
public record ResultDto(string? Problem, string? Bot = null);

/// <summary>A chat being linked.</summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="State">Waiting, Linked, Expired or Failed.</param>
/// <param name="SecondsLeft">How long the code still works.</param>
/// <param name="Problem">The last part of the key of the text that explains the problem.</param>
/// <param name="Url">The address with the code; only when it was just created.</param>
/// <param name="Qr">The QR code of the address, one text of 0 and 1 per row.</param>
public record LinkDto(Guid UserId, string State, int SecondsLeft, string? Problem, Uri? Url, string[]? Qr);
