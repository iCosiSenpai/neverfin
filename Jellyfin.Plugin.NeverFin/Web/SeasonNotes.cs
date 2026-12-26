using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Web;

/// <summary>
/// The line about where to continue reading, for the description of a season. It is only added to what Jellyfin
/// answers: nothing is ever written in its database, so it goes away with a switch, or with the plugin.
/// </summary>
/// <param name="library">The library.</param>
/// <param name="resolver">Finds the stories.</param>
/// <param name="store">Has the corrections and the languages.</param>
/// <param name="writer">Writes the line.</param>
/// <param name="localizer">The texts.</param>
/// <param name="isOn">Whether the admin wants it.</param>
/// <param name="language">The language the admin chose.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class SeasonNotes(
    ILibrary library,
    StoryResolver resolver,
    Store store,
    MessageWriter writer,
    Localizer localizer,
    Func<bool> isOn,
    Func<string> language,
    TimeProvider time,
    ILogger<SeasonNotes> logger) : IDisposable
{
    /// <summary>Every line starts with it: it says who wrote it, and it is how the line is found again.</summary>
    private const string Sign = "NeverFin: ";

    private const int MaxKnown = 500;

    private const int MaxSearches = 100;

    private static readonly TimeSpan _fresh = TimeSpan.FromHours(6);
    private static readonly TimeSpan _retry = TimeSpan.FromMinutes(15);

    private readonly Regex _line = Line(localizer);
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private ConcurrentDictionary<Guid, (AnimeStory? Story, DateTimeOffset Until)> _known = new();
    private int _searches;

    /// <summary>
    /// Gets the line for a season. The page never waits for it: what is not known yet is looked for meanwhile.
    /// </summary>
    /// <param name="userId">Who is reading.</param>
    /// <param name="seasonId">The season.</param>
    /// <param name="spoken">The languages their browser or app asks for, best first.</param>
    /// <returns>The line; null when there is nothing certain to say, or not yet.</returns>
    public string? Find(Guid userId, Guid seasonId, IEnumerable<string?> spoken)
    {
        if (!isOn() || library.GetUser(userId) is not { } user)
        {
            return null;
        }

        var (known, now) = (_known, time.GetUtcNow());
        var isKnown = known.TryGetValue(seasonId, out var found);
        if ((!isKnown || found.Until <= now) && Volatile.Read(ref _searches) < MaxSearches)
        {
            if (known.Count >= MaxKnown)
            {
                known.Clear();
            }

            // Also what keeps the next page from asking again, and when to try again if nobody answers.
            known[seasonId] = (found.Story, now + _retry);
            Interlocked.Increment(ref _searches);
            _ = Task.Run(() => SearchAsync(known, seasonId), CancellationToken.None);
        }

        return found.Story is { } story && writer.WhereToContinue(
            localizer.Choose([store.Read(s => s.People.GetValueOrDefault(userId)?.Language), language(), .. spoken, library.Language]),
            library.Tailor(userId, user, story)) is { } line ? Sign + line : null;
    }

    /// <summary>
    /// Forgets what is known, because the admin corrected something.
    /// </summary>
    public void Forget() => _known = new(); // a search that is still going writes in the old one

    /// <summary>
    /// Adds a line to a description.
    /// </summary>
    /// <param name="overview">The description.</param>
    /// <param name="line">The line.</param>
    /// <returns>Both.</returns>
    public static string Add(string? overview, string line) => string.IsNullOrEmpty(overview) ? line : $"{overview}\n\n{line}";

    /// <summary>
    /// Takes the line out of a description that comes back: whoever edits a season sends back the text they were shown.
    /// What they wrote around it stays, on the same line too.
    /// </summary>
    /// <param name="overview">The description.</param>
    /// <returns>The description without the line.</returns>
    public string? Remove(string? overview) => overview is null ? null : _line.Replace(overview, string.Empty);

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        _oneAtATime.Dispose();
    }

    private async Task SearchAsync(ConcurrentDictionary<Guid, (AnimeStory? Story, DateTimeOffset Until)> known, Guid seasonId)
    {
        try
        {
            // Whoever looks through a library opens many seasons in a row: the sources get one question at a time.
            await _oneAtATime.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                AnimeStory? story = null;
                if (library.Read(seasonId) is { } media)
                {
                    (_, story) = await resolver.ResolveAsync(store.Read(s => s.Complete(media)).Finished, store.Read(s => s.FindCorrection(media)), _stop.Token).ConfigureAwait(false);
                }

                known[seasonId] = (story is null ? null : story with { Watch = [] }, time.GetUtcNow() + _fresh);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // The server is closing.
        }
        catch (SourceException e)
        {
            logger.LogDebug("NeverFin will look for the line of a season again later: {Reason}", e.Message);
        }
        catch (Exception e)
        {
            logger.LogError(e, "NeverFin could not find the line of season {Season}", seasonId);
        }
        finally
        {
            Interlocked.Decrement(ref _searches);
        }
    }

    /// <summary>Recognises the sentences it can have written, in every language, and nothing else.</summary>
    private static Regex Line(Localizer localizer)
    {
        var sentences = string.Join('|', localizer.Languages
            .SelectMany(l => localizer.All(l, "message.season.").Values).Distinct().Select(Regex.Escape)
            .Select(s => s.Replace(@"\{type}", @"[^\r\n]{1,40}?", StringComparison.Ordinal)
                .Replace(@"\{chapter}", @"\d{1,6}", StringComparison.Ordinal)
                .Replace(@"\{volume}", @"\d{1,6}", StringComparison.Ordinal)));
        return new Regex($@"^{Sign}(?:{sentences})\s*|(?:(?:\r?\n){{1,2}}|[ \t])?{Sign}(?:{sentences})", RegexOptions.CultureInvariant);
    }
}
