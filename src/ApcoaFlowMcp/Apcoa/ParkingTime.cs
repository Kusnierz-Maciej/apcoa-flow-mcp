using System.Collections.Concurrent;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Models;

namespace ApcoaFlowMcp.Apcoa;

/// <summary>
/// Times are about the parking, so they're read and shown in the parking's time zone, wherever the user is (someone
/// may start a session for a car on the other side of the world). The API gives times in UTC and no zone; the zone
/// comes from the parking's coordinates (<see cref="ParkingTimeZones"/>, offline). A parking doesn't move, so its zone
/// is kept in memory, learnt <b>whenever a parking is seen</b> — every details call, search result and map pin, by
/// <see cref="CachingApcoaFlowApi"/>. Sessions carry the parking's id but no position: <see cref="GetZoneAsync"/> fills a gap
/// with one details call.
/// </summary>
public static class ParkingTime
{
    private static readonly ConcurrentDictionary<string, TimeZoneInfo> Known = new();

    // Parking name → parking id, for the session history: its entries name the parking but carry no id (2026-11-28).
    // Returns the id (not a zone) so that switching to ids, once history has them, only drops this map. The live test
    // History_list_still_has_no_parking_id says when.
    private static readonly ConcurrentDictionary<string, string> IdsByName = new(StringComparer.Ordinal);

    /// <summary>Notes that the parking called <paramref name="name"/> has the id <paramref name="parkingId"/>.</summary>
    public static void RememberName(string? name, string? parkingId)
    {
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrEmpty(parkingId)) IdsByName[name.Trim()] = parkingId;
    }

    /// <summary>The id of the parking called <paramref name="name"/>, if it was seen; null otherwise.</summary>
    public static string? IdByName(string? name) =>
        name is not null && IdsByName.TryGetValue(name.Trim(), out var id) ? id : null;

    /// <summary>The time zone of a parking at <paramref name="coordinates"/> (UTC when unknown).</summary>
    public static TimeZoneInfo Zone(Coordinates? coordinates) => ParkingTimeZones.For(coordinates);

    /// <summary>Notes the zone of the parking <paramref name="parkingId"/> at <paramref name="coordinates"/> and returns it.</summary>
    public static TimeZoneInfo Remember(string? parkingId, Coordinates? coordinates)
    {
        if (string.IsNullOrEmpty(parkingId) || coordinates is null) return Zone(coordinates);
        return Known.GetOrAdd(parkingId, _ => Zone(coordinates));
    }

    /// <summary>The zone of a parking: from memory, else from its details (one call); UTC if that fails.</summary>
    public static async Task<TimeZoneInfo> GetZoneAsync(IApcoaFlowApi api, string? parkingId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(parkingId)) return ApcoaFlowEndpoints.DefaultTimeZone;
        if (Known.TryGetValue(parkingId, out var zone)) return zone;
        try { return Remember(parkingId, (await api.GetSpaceAsync(parkingId, ct: ct)).Coordinates); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return ApcoaFlowEndpoints.DefaultTimeZone; }
    }

    /// <summary>The zone of a parking seen before; UTC otherwise.</summary>
    public static TimeZoneInfo Of(string? parkingId) =>
        parkingId is not null && Known.TryGetValue(parkingId, out var zone) ? zone : ApcoaFlowEndpoints.DefaultTimeZone;

    /// <summary>The time in the zone of the parking <paramref name="parkingId"/>, "UTC" added when it falls back to UTC.</summary>
    public static string At(DateTimeOffset utc, TimeProvider time, string? parkingId)
    {
        var zone = Of(parkingId);
        return Text.LocalTime(utc, time, zone) + Suffix(zone);
    }

    /// <summary>
    /// " UTC" for times in UTC (the place isn't known, or the parking's coordinates are at sea); empty for a parking's
    /// own local time, which every tool says is how times are given.
    /// </summary>
    public static string Suffix(TimeZoneInfo zone) => zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime ? " UTC" : "";
}
