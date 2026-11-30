using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: how parkings are found: <c>search</c> (brand, code, town; with and without a position: ordering, distance
/// unit, result size), <c>getByBoundingBox</c> (small/medium/large boxes: limits), and <c>spaces/{id}</c>. For every
/// parking seen it notes whether it has a polygon (<c>geoBorder</c>) and which fields aren't modelled yet. Read-only.
/// WHY: the parking search and current-location tools are built on these (nearest = polygon distance, else point).
/// FOUND (2026-11-27): bbox items carry <c>geoBorder</c> (78 of 525 PL parkings), as
/// <c>{coordinates: [{latitude, longitude}…] (closed ring), color: null}</c>.
/// FOUND (2026-11-27): <c>search</c> with a position is sorted nearest first, <c>distance</c> in km; default 20 hits,
/// <c>size=50</c> gave 30 (a cap?). Without a position the order looks arbitrary and the SAME names come with
/// DIFFERENT ids (Jelenia Góra Sobieskiego 58: c78e0ce2… with a position, 9edcfda3… without): check which id
/// quotes. Search hits have no polygon; <c>spaces/{id}</c> neither (only bbox pins). "Carrefour" → 1 space in PL
/// (Warszawa). Location code search ("22941") → exactly that parking. bbox ±0.005° at Czarny Dunajec: 8 pins, 7 with
/// a polygon (6–21 pts, closed); ±0.5° zoom 10 around Katowice: 25 pins. <c>spaces/{id}</c> of 4 Biedronkas:
/// <c>maxDuration 43200</c>, <c>defaultLengthOfStayInMinutes 90</c>, <c>parkingOverview</c> is a list
/// <c>[{title, imageUrl}]</c>.
/// FOUND (2026-11-27): <c>Zoom</c> changes nothing (8–18: same 25 pins around Katowice) and there's no cap: the
/// whole of Poland returns all 525 pins at zoom 6 and 16.
/// </summary>
public sealed class FindParkingsScenario : IScenario
{
    public string Name => "find-parkings";
    public string Description => "Parking search: search / getByBoundingBox / spaces/{id}, outlines (geoBorder), zoom. Read-only.";

    private static readonly (string Name, double Lat, double Lon) Katowice = ("Katowice", 50.2599, 19.0216);
    private static readonly (string Name, double Lat, double Lon) Ostrow = ("Ostrów Wlkp.", 51.651796, 17.836953);
    private static readonly (string Name, double Lat, double Lon) CzarnyDunajec = ("Czarny Dunajec (has a polygon)", 49.4410, 19.8555);

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var seenIds = new List<string>();

        async Task Search(string? text, (string Name, double Lat, double Lon)? at, int? size = null)
        {
            var response = await api.SearchAsync(new SearchQuery
            {
                Query = text, Latitude = at?.Lat, Longitude = at?.Lon, Size = size, IsParking = true, IsCharging = false,
            }, ct);
            run.Log($"search '{text}' at {at?.Name ?? "(no position)"} size={size?.ToString() ?? "default"}: " +
                    $"{response.Spaces.Count} parkings, {response.Places.Count} places, {response.Chargers.Count} chargers");
            foreach (var s in response.Spaces)
            {
                run.Log($"   parking {s.Id} '{s.Name}' code={s.TariffCode} distance={s.Distance} " +
                        $"" +
                        $"address='{s.Address?.DisplayValue}' extra=[{Keys(s.Extra)}]");
                seenIds.Add(s.Id);
            }
            foreach (var p in response.Places.Take(3))
                run.Log($"   place '{p.Name}' distance={p.Distance} '{p.Address?.DisplayValue}'");
        }

        await Search("Biedronka", Katowice);
        await Search("Biedronka", null);
        await Search("Biedronka", Katowice, size: 50);
        await Search("Carrefour", Katowice);
        await Search("22941", null);       // Ostrów's location code
        await Search("Ostrów", null);
        await Search("Czarny Dunajec", CzarnyDunajec);

        async Task Box((string Name, double Lat, double Lon) at, double halfDeg, int zoom)
        {
            var pins = await api.GetSpacesByBoundingBoxAsync(new BoundingBoxQuery
            {
                NeLatitude = at.Lat + halfDeg, NeLongitude = at.Lon + halfDeg,
                SwLatitude = at.Lat - halfDeg, SwLongitude = at.Lon - halfDeg, Zoom = zoom,
            }, ct);
            var withPolygon = pins.Count(s => s.GeoBorder is { Coordinates.Count: > 0 });
            run.Log($"bbox {at.Name} ±{halfDeg}° zoom {zoom}: {pins.Count} pins, {withPolygon} with a polygon");
            foreach (var s in pins.Take(15))
            {
                run.Log($"   {s.Id} '{s.Name}' {s.ParkingType} polygon={Polygon(s.GeoBorder)} extra=[{Keys(s.Extra)}]");
                seenIds.Add(s.Id);
            }
        }

        await Box(CzarnyDunajec, 0.005, 16);
        await Box(Ostrow, 0.01, 15);
        await Box(Katowice, 0.05, 13);
        await Box(Katowice, 0.5, 10);

        // Does Zoom change what comes back (clustering / caps)? Same box, several zooms.
        foreach (var zoom in new[] { 8, 10, 13, 16, 18 })
        {
            var pins = await api.GetSpacesByBoundingBoxAsync(new BoundingBoxQuery
            {
                NeLatitude = Katowice.Lat + 0.5, NeLongitude = Katowice.Lon + 0.5,
                SwLatitude = Katowice.Lat - 0.5, SwLongitude = Katowice.Lon - 0.5, Zoom = zoom,
            }, ct);
            run.Log($"zoom probe ±0.5° Katowice zoom {zoom}: {pins.Count} pins");
        }
        foreach (var zoom in new[] { 6, 16 })
        {
            var pins = await api.GetSpacesByBoundingBoxAsync(new BoundingBoxQuery
            {
                NeLatitude = 54.9, NeLongitude = 24.2, SwLatitude = 49.0, SwLongitude = 14.1, Zoom = zoom,
            }, ct);
            run.Log($"zoom probe all of Poland zoom {zoom}: {pins.Count} pins");
        }

        foreach (var id in seenIds.Distinct().Take(4))
        {
            var parking = await api.GetSpaceAsync(id, ct: ct);
            run.Log($"parking {parking.Id} '{parking.Name}': code={parking.TariffCode} maxDuration={parking.MaxDuration?.ToString() ?? "none"} min, " +
                    $"cta={parking.CtaButtonType}, autoStart={parking.SessionsStartAutomatically}, defaultStay={parking.DefaultLengthOfStayInMinutes} min, " +
                    $"price sections={parking.Prices.Count}, address={parking.Address?.DisplayValue}, extra=[{Keys(parking.Extra)}]");
        }
    }

    private static string Polygon(GeoBorder? border) =>
        border is null ? "no" : $"{border.Coordinates.Count} pts, closed={border.Coordinates.FirstOrDefault() == border.Coordinates.LastOrDefault()}";

    private static string Keys(Dictionary<string, System.Text.Json.JsonElement>? extra) =>
        extra is null ? "" : string.Join(", ", extra.Keys);
}
