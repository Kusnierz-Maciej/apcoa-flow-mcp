using System.Globalization;
using ApcoaFlowApiClient;

namespace ApcoaFlowMcp.Apcoa;

/// <summary>How tool results write durations, times and distances.</summary>
public static class Text
{
    /// <summary>
    /// Said for a session without an end time (<c>sessions</c> <c>endDate: null</c>: plate recognition, or a pay-on-exit
    /// parking started in the app): nothing ends it, so the user has to.
    /// </summary>
    public const string NoEndReminder = "it has no end time and runs until it's ended: remember to end it (end_session) when you leave";

    /// <summary>
    /// A pay-on-exit parking (<c>ctaButtonType: "pay"</c>; web app 26.12.1, 2026-11-29): the app starts a session there
    /// with no duration and no end ("the amount is charged when you leave"). Not supported yet (user, 2026-11-29: a
    /// later to-do, see docs/API-NOTES.md "Pay on exit"), so the tools only say so.
    /// </summary>
    public const string PayOnExit = "it's a pay-on-exit parking, and this kind of parking isn't supported yet";

    public static string Duration(int minutes) => minutes switch
    {
        < 60 => $"{minutes} min",
        _ when minutes % (24 * 60) == 0 => minutes == 24 * 60 ? "1 day" : $"{minutes / (24 * 60)} days",
        _ when minutes % 60 == 0 => minutes == 60 ? "1 h" : $"{minutes / 60} h",
        _ => $"{minutes / 60} h {minutes % 60} min",
    };

    /// <summary>A time whose place isn't known: UTC, labelled ("14:00 UTC").</summary>
    public static string LocalTime(DateTimeOffset utc, TimeProvider time) =>
        LocalTime(utc, time, ApcoaFlowEndpoints.DefaultTimeZone) + ParkingTime.Suffix(ApcoaFlowEndpoints.DefaultTimeZone);

    /// <summary>The time in <paramref name="zone"/> (a parking's, see <see cref="ParkingTime"/>); "HH:mm" today, else with the date.</summary>
    public static string LocalTime(DateTimeOffset utc, TimeProvider time, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(utc, zone);
        var today = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).Date;
        return local.Date == today
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string Meters(double m) =>
        m < 1000 ? FormattableString.Invariant($"{m:0} m") : FormattableString.Invariant($"{m / 1000:0.0} km");
}
