using System.Globalization;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The time zones a person can choose, called as the browsers call them: "Europe/Rome".
/// Browsers and servers do not always agree on their names: Chrome still says "Asia/Calcutta", which the Jellyfin container does not have.
/// </summary>
internal static class Zones
{
    /// <summary>Gets their names, in order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. (OperatingSystem.IsWindows() ? FromWindows(Known()) : Known()).Where(id => id == "UTC" || id.Contains('/', StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>
    /// Windows has names of its own, and one of them stands for many places: "W. Europe Standard Time" is Rome in Italy and Berlin in Germany.
    /// </summary>
    /// <param name="names">The names Windows gives.</param>
    /// <returns>The places, and what already had the usual name.</returns>
    internal static IEnumerable<string> FromWindows(IEnumerable<string> names)
    {
        var countries = CultureInfo.GetCultures(CultureTypes.SpecificCultures).Select(c => new RegionInfo(c.Name).TwoLetterISORegionName).Distinct().ToList();
        foreach (var name in names)
        {
            yield return name;
            foreach (var country in countries)
            {
                if (TimeZoneInfo.TryConvertWindowsIdToIanaId(name, country, out var place))
                {
                    yield return place;
                }
            }
        }
    }

    private static IEnumerable<string> Known() => TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id);
}
