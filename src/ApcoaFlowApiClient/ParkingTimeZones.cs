using ApcoaFlowApiClient.Models;
using GeoTimeZone;

namespace ApcoaFlowApiClient;

/// <summary>
/// A parking's time zone from its coordinates (the API gives no zone): an offline lookup in the IANA time-zone
/// boundaries (GeoTimeZone), exact even in countries with several zones. Pins, search results and details all carry
/// coordinates. The live test <c>Every_parking_on_the_map_has_a_time_zone</c> checks every pin resolves.
/// </summary>
public static class ParkingTimeZones
{
    /// <summary>
    /// The zone at a position; <b>UTC at sea</b> (the lookup's "UTC" / "Etc/…": the API has a few pins with wrong
    /// coordinates, e.g. a Newcastle parking at +1.6° instead of −1.6°, 2026-11-28 — the user chose UTC for those);
    /// null when this system doesn't know the zone.
    /// </summary>
    public static TimeZoneInfo? At(double latitude, double longitude)
    {
        var id = TimeZoneLookup.GetTimeZone(latitude, longitude).Result;
        if (IsAtSea(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return null; }
    }

    /// <summary>True for the zones the lookup gives at sea, outside every country.</summary>
    public static bool IsAtSea(string zoneId) => zoneId is "UTC" or "Etc/UTC" || zoneId.StartsWith("Etc/", StringComparison.Ordinal);

    /// <summary>The zone of a parking at <paramref name="coordinates"/> (UTC at sea), else the app's (Europe/Warsaw).</summary>
    public static TimeZoneInfo For(Coordinates? coordinates) =>
        coordinates is null ? ApcoaFlowEndpoints.AppTimeZone : At(coordinates.Latitude, coordinates.Longitude) ?? ApcoaFlowEndpoints.AppTimeZone;
}
