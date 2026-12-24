using Jellyfin.Plugin.NeverFin.Storage;

namespace Jellyfin.Plugin.NeverFin.Delivery;

/// <summary>
/// Works out when a message may leave, in the time zone of the person.
/// </summary>
public static class Schedule
{
    /// <summary>When the messages over the daily limit arrive, all together, the day after.</summary>
    public const int Morning = 9;

    /// <summary>
    /// Tells when a new message should leave.
    /// </summary>
    /// <param name="choices">What the person chose.</param>
    /// <param name="now">Now.</param>
    /// <param name="zone">Their time zone.</param>
    /// <returns>Now, or the next daily or weekly appointment.</returns>
    public static DateTimeOffset First(Choices choices, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.When == Choices.Now ? now : Next(now, choices.Hour, zone, choices.When == Choices.Weekly ? choices.Day : null);
    }

    /// <summary>
    /// Tells whether a message that is due has to wait more.
    /// </summary>
    /// <param name="choices">What the person chose.</param>
    /// <param name="now">Now.</param>
    /// <param name="zone">Their time zone.</param>
    /// <param name="sent">When the latest messages left on the same channel.</param>
    /// <returns>Until when; null when it can leave.</returns>
    public static DateTimeOffset? Hold(Choices choices, DateTimeOffset now, TimeZoneInfo zone, IEnumerable<DateTimeOffset> sent)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        if (choices is { QuietFrom: { } from, QuietTo: { } to } && (from < to ? local.Hour >= from && local.Hour < to : from > to && (local.Hour >= from || local.Hour < to)))
        {
            return Next(now, to, zone);
        }

        return choices.MaxPerDay > 0 && sent.Count(t => TimeZoneInfo.ConvertTime(t, zone).Date == local.Date) >= choices.MaxPerDay
            ? At(local.Date.AddDays(1), Morning, zone)
            : null;
    }

    /// <summary>
    /// Finds the next time a clock shows an hour, on a day of the week if there is one.
    /// </summary>
    private static DateTimeOffset Next(DateTimeOffset now, int hour, TimeZoneInfo zone, int? day = null)
    {
        for (var date = TimeZoneInfo.ConvertTime(now, zone).Date; ; date = date.AddDays(1))
        {
            if ((day is null || (int)date.DayOfWeek == day) && At(date, hour, zone) is var next && next > now)
            {
                return next;
            }
        }
    }

    private static DateTimeOffset At(DateTime date, int hour, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date, DateTimeKind.Unspecified).AddHours(hour);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15); // the hour that is skipped when the clocks go forward
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
