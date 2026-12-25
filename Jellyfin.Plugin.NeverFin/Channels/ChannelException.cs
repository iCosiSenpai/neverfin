using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>Why a channel refused, in terms of what a person can do about it.</summary>
public enum ChannelProblem
{
    /// <summary>What was written does not have the right shape.</summary>
    Shape,

    /// <summary>The address of the server is not safe: a key would travel in the clear.</summary>
    Server,

    /// <summary>The key, the password or the token is wrong or was revoked.</summary>
    Token,

    /// <summary>The person cannot be reached there any more: blocked, deleted, unknown.</summary>
    Blocked,

    /// <summary>Another program is using the same bot.</summary>
    Busy,

    /// <summary>Too many messages: wait.</summary>
    Wait,

    /// <summary>The server cannot reach the service.</summary>
    Unreachable,

    /// <summary>The channel took the message, but the service behind it did not. Some may have got it, so it is not tried for days.</summary>
    Refused,

    /// <summary>The account has no credit left, or reached its spending limit.</summary>
    Credit,

    /// <summary>At that address there is something else.</summary>
    Address,

    /// <summary>The service does not know the model.</summary>
    Model,

    /// <summary>The service answered, but with something that cannot be used.</summary>
    Answer,

    /// <summary>The admin does not want it to be asked more than this in a day.</summary>
    Limit,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>
/// A channel refused something. The message never contains a secret.
/// </summary>
/// <param name="channel">The channel.</param>
/// <param name="problem">What went wrong.</param>
/// <param name="description">The words of the service, already cleaned with <see cref="Clean"/>.</param>
/// <param name="retryAfter">How long the service asks to wait.</param>
public sealed partial class ChannelException(string channel, ChannelProblem problem, string description, TimeSpan? retryAfter = null) : Exception($"{channel}: {problem} ({description})")
{
    private const int MaxDescription = 200;

    /// <summary>Gets what went wrong.</summary>
    public ChannelProblem Problem { get; } = problem;

    /// <summary>Gets how long the service asks to wait.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter is { } wait ? TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 1, 3600)) : null;

    /// <summary>Gets the last part of the key of the text that explains the problem.</summary>
    public string Key => KeyOf(Problem);

    /// <summary>
    /// Gets the name of a problem, as used in the texts of the page.
    /// </summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The last part of the key of the text.</returns>
    public static string KeyOf(ChannelProblem problem) => problem.ToString().ToLowerInvariant();

    /// <summary>
    /// Makes the words of a service safe for the log: they may repeat the request, and the request contains secrets.
    /// </summary>
    /// <param name="description">The words.</param>
    /// <param name="secrets">What must not appear.</param>
    /// <returns>One short line.</returns>
    public static string Clean(string description, params IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(description);

        // Inside JSON a key may be written in another way: "/" as "\/" and "+" as "\u002B".
        description = Escaped().Replace(description, m => m.Groups[1].Success ? ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString() : "/");
        foreach (var secret in secrets.Where(s => s.Length > 3))
        {
            description = description.Replace(secret, "(secret)", StringComparison.Ordinal).Replace(Uri.EscapeDataString(secret), "(secret)", StringComparison.Ordinal);
        }

        var line = string.Concat(description.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return line.Length > MaxDescription ? line[..MaxDescription] : line;
    }

    [GeneratedRegex(@"\\(?:u([0-9a-fA-F]{4})|/)")]
    private static partial Regex Escaped();
}
