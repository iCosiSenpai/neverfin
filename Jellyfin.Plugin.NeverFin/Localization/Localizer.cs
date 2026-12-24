using System.Collections.Frozen;
using System.Text.Json;

namespace Jellyfin.Plugin.NeverFin.Localization;

/// <summary>
/// The texts of the plugin. Every language is one JSON file next to this class: adding a file adds a language.
/// </summary>
public class Localizer
{
    /// <summary>
    /// The language used when a text or a whole language is missing.
    /// </summary>
    public const string Fallback = "en";

    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _languages = Load();

    /// <summary>
    /// Gets the codes of the available languages.
    /// </summary>
    public IReadOnlyList<string> Languages => [.. _languages.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    /// Picks the first available language among the candidates: "pt-BR" as it is when there is one, otherwise "pt".
    /// </summary>
    /// <param name="candidates">Language codes, best first. Empty ones and "auto" are skipped.</param>
    /// <returns>An available language code.</returns>
    public string Choose(params IEnumerable<string?> candidates)
        => candidates
            .OfType<string>()
            .SelectMany(c => new[] { c.Replace('_', '-'), c.Split('-', '_')[0] })
            .Select(c => _languages.Keys.FirstOrDefault(k => k.Equals(c, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(c => c is not null) ?? Fallback;

    /// <summary>
    /// Gets every text of a language whose key starts with a prefix, with English filling the gaps.
    /// </summary>
    /// <param name="language">The language code.</param>
    /// <param name="prefix">The key prefix.</param>
    /// <returns>Texts by key.</returns>
    public IReadOnlyDictionary<string, string> All(string language, string prefix)
        => _languages[Fallback].Keys
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(k => k, k => Get(language, k), StringComparer.Ordinal);

    /// <summary>
    /// Gets one text and fills its {placeholders}.
    /// </summary>
    /// <param name="language">The language code.</param>
    /// <param name="key">The key of the text.</param>
    /// <param name="values">Placeholder names and values.</param>
    /// <returns>The text, in English when the translation is missing.</returns>
    public string Get(string language, string key, params (string Name, object? Value)[] values)
    {
        if (!(_languages.TryGetValue(language, out var texts) && texts.TryGetValue(key, out var text))
            && !_languages[Fallback].TryGetValue(key, out text))
        {
            return key;
        }

        foreach (var (name, value) in values)
        {
            text = text.Replace("{" + name + "}", Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        return text;
    }

    private static FrozenDictionary<string, FrozenDictionary<string, string>> Load()
    {
        var assembly = typeof(Localizer).Assembly;
        var prefix = typeof(Localizer).Namespace + ".";
        return assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .ToFrozenDictionary(
                n => n[prefix.Length..^".json".Length],
                n =>
                {
                    using var stream = assembly.GetManifestResourceStream(n)!;
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!.ToFrozenDictionary(StringComparer.Ordinal);
                },
                StringComparer.Ordinal);
    }
}
