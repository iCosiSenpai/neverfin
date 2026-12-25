using System.Net.Mime;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Writing;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The AI that writes a few words above the facts. For administrators only; its key goes in and never comes out.
/// </summary>
[ApiController]
[Route("NeverFin/Setup/Ai")]
[Authorize(Policy = Policies.RequiresElevation)]
[Produces(MediaTypeNames.Application.Json)]
public class AiController(Store store, AiClient client, Narrator narrator, Localizer localizer, ILogger<AiController> logger) : ControllerBase
{
    private const int MaxExtra = 1000;
    private const int MostPerDay = 1000;

    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Gets the services, the one in use and how it is going.
    /// </summary>
    /// <param name="language">The language of the page.</param>
    /// <returns>The state of the AI.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<AiDto> GetAi([FromQuery] string? language)
    {
        var settings = store.Settings(AiProvider.Settings);
        var choices = store.Read(s => s.Ai);
        var spoken = localizer.Choose(language);
        return new AiDto(
            [.. AiProvider.All.Select(p => new AiProviderDto(p.Id, [.. p.Fields.Select(f => FieldDto.From(f, settings?["provider"] == p.Id ? settings : null))]))],
            settings?["provider"],
            settings?["model"] is { Length: > 0 } model ? model : null,
            choices,
            narrator.UsedToday(),
            narrator.LastProblem?.Key,
            narrator.LastProblem?.Time,
            [.. Instructions.Tones.Keys],
            Instructions.Write(spoken, choices.Tone, choices.Extra),
            Example(spoken).Content);
    }

    /// <summary>
    /// Checks the key of a service and saves it. No text is written until a model is tried.
    /// </summary>
    /// <param name="provider">The service.</param>
    /// <param name="request">What the admin wrote.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The models, or what is wrong.</returns>
    [HttpPost("Connect/{provider}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ModelsDto>> Connect([FromRoute] string provider, [FromBody] FieldsDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (AiProvider.Find(provider) is not { } found)
        {
            return NotFound();
        }

        var saved = store.Settings(AiProvider.Settings) is { } old && old["provider"] == provider ? old : null;
        var (settings, problem) = request.Read(found.Fields, saved);
        if (problem is not null)
        {
            return new ModelsDto(problem, []);
        }

        settings.Values["provider"] = provider;
        try
        {
            var models = await client.GetModelsAsync(settings, cancellationToken).ConfigureAwait(false);
            if (saved is not null && found.Fields.All(f => FieldsDto.IsSame(f, saved, settings)))
            {
                return new ModelsDto(null, models); // the same as before: the model in use stays
            }

            store.SetSettings(AiProvider.Settings, settings);
            narrator.StartAgain();
            return new ModelsDto(null, models);
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin cannot use an AI: {Reason}", e.Message);
            return new ModelsDto(e.Key, []);
        }
    }

    /// <summary>
    /// Has an example written by a model and, when it comes out well, uses that model from now on.
    /// </summary>
    /// <param name="request">The name of the model.</param>
    /// <param name="language">The language of the page.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>The example, or what is wrong; nothing yet when it takes long.</returns>
    [HttpPost("Model")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<Trial>> TryModel([FromBody] ValueDto request, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = request.Value.Trim();
        if (model.Length is 0 or > 200)
        {
            return new Trial("empty", null);
        }

        return narrator.Try(model, Example(localizer.Choose(language))) ? await GetTrial(cancellationToken).ConfigureAwait(false) : NotFound();
    }

    /// <summary>
    /// Goes on waiting for the example. Every wait is short: what stands between the browser and the server may cut the long ones.
    /// </summary>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>The example, or what is wrong; nothing yet when it takes long.</returns>
    [HttpGet("Model")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<Trial>> GetTrial(CancellationToken cancellationToken)
    {
        if (narrator.Trial is not { } trial)
        {
            return NotFound();
        }

        try
        {
            return await trial.WaitAsync(_patience, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new Trial(null, null);
        }
    }

    /// <summary>
    /// Saves how the AI writes.
    /// </summary>
    /// <param name="choices">The choices.</param>
    /// <returns>What is wrong, if anything.</returns>
    [HttpPost("Choices")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ResultDto> SaveChoices([FromBody] AiChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Tone is null || !Instructions.Tones.ContainsKey(choices.Tone) || choices.Extra is not { Length: <= MaxExtra } || choices.MaxPerDay is < 1 or > MostPerDay)
        {
            return BadRequest();
        }

        store.Change(s => s.Ai = choices);
        narrator.StartAgain();
        return new ResultDto(null);
    }

    /// <summary>
    /// Forgets the service and its key.
    /// </summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Remove")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Remove()
    {
        store.SetSettings(AiProvider.Settings, null);
        narrator.StartAgain();
        return NoContent();
    }

    /// <summary>
    /// Makes up a story to try a model with. It does not exist, so that nobody takes it for a piece of information.
    /// </summary>
    private Facts Example(string language)
    {
        string Text(string key) => localizer.Get(language, "ai.example." + key);
        var book = new BookData("MangaUpdates", new Uri("https://example.org"), Text("book"), "Manga", false, "12 Volumes (Ongoing)", 96, null, null, false, true, []);
        var film = new AniListMedia { Id = 1, Format = "MOVIE", Status = "NOT_YET_RELEASED", Title = new AniListTitle(Text("film"), null, null) };
        var end = new SeasonEnd(Certainty.Confirmed, string.Empty, new ChapterPoint(5, 40, false, false, string.Empty, string.Empty), 41, 6);
        return Facts.From(language, Text("title"), 1, new AnimeStory(1, false, [new BookStory(1, book, end, new BookLength(96, 12))], [new WatchStory("SEQUEL", film, null)]), localizer)!;
    }
}

/// <summary>The AI.</summary>
/// <param name="Providers">The services.</param>
/// <param name="Provider">The one that was chosen; null for none.</param>
/// <param name="Model">The model in use; null until one is tried.</param>
/// <param name="Choices">How it writes.</param>
/// <param name="UsedToday">How many times it was asked today.</param>
/// <param name="Problem">The last problem; null when the last text came out well.</param>
/// <param name="ProblemTime">When it happened.</param>
/// <param name="Tones">The tones.</param>
/// <param name="Instructions">What it is asked to do.</param>
/// <param name="Example">What it is told, for a story that does not exist.</param>
public record AiDto(
    IReadOnlyList<AiProviderDto> Providers, string? Provider, string? Model, AiChoices Choices, int UsedToday, string? Problem, DateTimeOffset? ProblemTime, IReadOnlyList<string> Tones, string Instructions, string Example);

/// <summary>A service with a language model.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Fields">What the admin fills in.</param>
public record AiProviderDto(string Id, IReadOnlyList<FieldDto> Fields);

/// <summary>The models of a service.</summary>
/// <param name="Problem">What is wrong, if anything.</param>
/// <param name="Models">Their names; none when the service does not say.</param>
public record ModelsDto(string? Problem, IReadOnlyList<string> Models);
