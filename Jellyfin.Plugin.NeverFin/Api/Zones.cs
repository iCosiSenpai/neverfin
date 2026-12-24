namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// The time zones this server knows. Browsers and servers do not always agree on their names: Chrome still says
/// "Asia/Calcutta", which the Jellyfin container does not have.
/// </summary>
internal static class Zones
{
    /// <summary>Gets their names, in order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id).Where(id => id == "UTC" || id.Contains('/', StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
}
