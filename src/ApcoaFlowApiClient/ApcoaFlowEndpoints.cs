namespace ApcoaFlowApiClient;

/// <summary>
/// Fixed addresses and app identity of the APCOA Flow API, as the APCOA Flow app 26.12.1 (web and mobile) uses them.
/// Observed 2026-11-27; see docs/API-NOTES.md.
/// </summary>
public static class ApcoaFlowEndpoints
{
    /// <summary>The REST API: every <c>/api/v1/…</c> call.</summary>
    public const string ApiBaseUrl = "https://api.nucleus.apcoaflow.com";

    /// <summary>The OpenIddict OAuth server; <c>/connect/token</c> serves the password and refresh grants.</summary>
    public const string AuthBaseUrl = "https://auth.prd.nucleus.valuespaces.io";

    /// <summary>The app's public OAuth client (no secret).</summary>
    public const string ClientId = "flownextapp.prd.nucleus.valuespaces.io";

    /// <summary><c>offline_access</c> makes the token endpoint return a refresh token.</summary>
    public const string Scope = "offline_access";

    /// <summary>
    /// Headers the web app sends on every API call. <c>x-user-agent</c> names the app build; the server's
    /// behaviour for other values is unknown, so we send the app's own.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> AppHeaders = new Dictionary<string, string>
    {
        ["x-user-agent"] = "Flow 26.12.1 (Web)",
        ["Accept-Language"] = "en",
    };

    /// <summary>
    /// The app sends the device's UTC offset in minutes (<c>60</c> in Poland in winter). It changes nothing in the
    /// answers (2026-11-28: history, details, quotes, sessions, profile identical for 60, 0 and −300); the server sends
    /// the offset of <see cref="DefaultTimeZone"/>.
    /// </summary>
    public const string TimezoneOffsetHeader = "X-Timezone-Offset";

    /// <summary>
    /// The zone for times whose place isn't known (history entries, a parking without a position): <b>UTC</b>, and
    /// such times are labelled "UTC". Times of a known parking use its own zone (<see cref="ParkingTimeZones"/>).
    /// </summary>
    public static readonly TimeZoneInfo DefaultTimeZone = TimeZoneInfo.Utc;

    /// <summary>The current <see cref="TimezoneOffsetHeader"/> value.</summary>
    public static string TimezoneOffsetMinutes(DateTimeOffset now) =>
        ((int)DefaultTimeZone.GetUtcOffset(now).TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
