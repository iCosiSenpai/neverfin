using Jellyfin.Plugin.NeverFin.Localization;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>What an AI is asked to do, in the language of the reader. The administrator reads it on the page, and can add to it.</summary>
public static class Instructions
{
    /// <summary>The longest text for a TV screen.</summary>
    public const int MaxShort = 140;

    /// <summary>The longest text for a phone.</summary>
    public const int MaxFull = 700;

    /// <summary>The tone when nobody chose one.</summary>
    public const string Warm = "warm";

    /// <summary>Gets the tones, as they are saved. Their words are in the texts, under "ai.tone".</summary>
    public static IReadOnlyList<string> Tones { get; } = [Warm, "plain", "playful"];

    /// <summary>
    /// Writes the instructions.
    /// </summary>
    /// <param name="localizer">The texts.</param>
    /// <param name="language">The language of the reader.</param>
    /// <param name="tone">One of <see cref="Tones"/>.</param>
    /// <param name="extra">What the administrator adds.</param>
    /// <returns>The instructions.</returns>
    public static string Write(Localizer localizer, string language, string tone, string extra)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(extra);
        extra = extra.Trim();
        return localizer.Get(
            language,
            "ai.prompt",
            ("tone", localizer.Get(language, "ai.tone." + (Tones.Contains(tone) ? tone : Warm))),
            ("extra", extra.Length == 0 ? string.Empty : $"\n{localizer.Get(language, "ai.prompt.extra", ("text", extra))}\n"));
    }
}
