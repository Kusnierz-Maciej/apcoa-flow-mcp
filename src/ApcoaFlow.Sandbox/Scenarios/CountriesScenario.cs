using ApcoaFlow.Sandbox.Dumping;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Models;
using Microsoft.Extensions.DependencyInjection;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: one parking per country (by time zone, from the zoomed-out map): details (price rows, payment providers,
/// longest stay, preselected stay), the rules text and a 1-hour quote for the test car. Read-only.
/// WHY: the server mustn't assume Poland (de-Polishing, 2026-11-28): currency, labels, addresses, payment.
/// FOUND (2026-11-28): PL PLN (prepaymentMode autoCharge), SE SEK, NO NOK (PSPs vipps, nets, stripe), DK DKK, IT EUR,
/// AT EUR (autoCharge), DE EUR (maxDuration 300 → rows 1 h / 2 h only), GB GBP (no price rows; quotes work, PSP nmi);
/// most non-Polish parkings quote prepaymentMode "none" (charged at the end). Labels are English everywhere ("Up to
/// 1 hour", "Max day price"); rules are in the local language. The test car quotes everywhere.
/// FOUND (2026-11-28): a name-only search anchored in Poland finds Tromsø, Aalborg and Newcastle parkings the same as
/// from a local position (the anchor only orders); "Mannheim" finds nothing (the search doesn't match that address).
/// FOUND (2026-11-28): accounts have no currency (profile: no currency/country); the parking's tariff sets it. APCOA's
/// own per-currency limit (users/settings autoPayment) is the ANPR automatic payment limit for camera parkings only —
/// not used by the server (see API-NOTES).
/// FOUND (2026-12-11): IE is new (11 pins). The one checked (Douglas East Village, Cork): EUR, like GB no price rows and
/// PSP nmi, a 1-hour quote works (EUR 1.90, prepaymentMode "none").
/// </summary>
public sealed class CountriesScenario : IScenario
{
    public string Name => "countries";
    public string Description => "One parking per country: details, rules, payment, a 1-hour quote. Read-only.";

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var car = (await api.GetVehiclesAsync(ct)).First();
        var pins = await api.GetSpacesByBoundingBoxAsync(new BoundingBoxQuery
        {
            SwLatitude = 34, SwLongitude = -25, NeLatitude = 72, NeLongitude = 45, Zoom = 3,
        }, ct);
        var perZone = pins.Where(p => p.Coordinates is not null)
            .GroupBy(p => ParkingTimeZones.At(p.Coordinates!.Latitude, p.Coordinates.Longitude)?.Id ?? "?");
        foreach (var zone in perZone.OrderBy(g => g.Key))
        foreach (var pin in zone.Take(3))
        {
            try
            {
                var d = await api.GetSpaceAsync(pin.Id, [1, 2, 24], ct);
                var rows = string.Join("; ", d.Prices.SelectMany(s => s.Prices).Where(i => !string.IsNullOrEmpty(i.Price)).Select(i => $"{i.Label} = {i.Price}"));
                var quote = await api.GetPriceAsync(new PriceQuery { SpaceId = pin.Id, LicensePlateId = car.Id, Duration = 3600 }, ct);
                run.Log($"{zone.Key} {d.CountryCode} | {d.Name} | {d.Address?.DisplayValue} | rows: {rows} | 1 h: {quote.TotalPrice} " +
                        $"({quote.PrepaymentMode}) | PSPs {string.Join(",", d.AllowedPSPs)} | max {d.MaxDuration} | preselected {d.DefaultLengthOfStayInMinutes}");
                break;
            }
            catch (Refit.ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
        }
    }
}
