using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: for parkings found by name (<c>SANDBOX_QUERIES</c>, comma-separated; default a mix of capped, hourly, street-zone
/// and shop parkings in several countries): the price curve of a stay starting now (<c>priceOptions</c> 1–23), hour 24
/// ("Max day price") and one 24 h quote for the default car (the rows are its prices). Per parking: the hour the curve
/// reaches the day max, the first hour above it, and where local and UTC midnight fall in the stay. Read-only, ≤ 24 h.
/// WHY: does a day cap reset at a calendar day (local or UTC midnight) or 24 h after the start, and is "Max day price"
/// what a 24 h stay costs? (user, 2026-11-30, after the night check below showed the row's day is the UTC day).
/// FOUND (2026-11-30 00:33 local, Sunday 23:33 UTC): the row's day is the UTC day — five Polish zones free on Sunday
/// and paid on Monday read 0.00 (sandbox parking-pricing FOUND).
/// FOUND (2026-11-30 09:15 local, 08:15 UTC, 30 parkings in PL, NO, SE, DK, AT): a day cap counts 24 h from the start, not a
/// calendar day: every capped parking stayed at its cap through local midnight (hour 15) and UTC midnight (hour 16)
/// to hour 23, and its 24 h quote = the cap (Chorzów ul. Moniuszki 30 from 8 h, Tromsø UNN Åsgård NOK 252, Fabryczna
/// City Kraków 52 from 13 h, Poznań PKP 80, Racibórz hospital 30, Przeworsk PKS 35, Kostrzyn hospital 24, Chopin P47 50,
/// Wien Grossfeldsiedlungsbad EUR 12, SPP Turek 17.50). Uncapped parkings (Chopin P42/P43, Bytom, Wrocław Dworzec
/// Zachodni, Stockholm, Odense, every Biedronka) never reach it: there "Max day price" = 24 × the hourly rate = the
/// 24 h quote (Biedronka 69–90 PLN, Wrocław Wróblewskiego 690). 26 of 30 had day max = 24 h quote; the rest are
/// day-dependent: daytime street zones add the next morning's paid hours in local time (SPP Czarny Dunajec: 19 by
/// 16:15, 20 at 23 h, 23 for 24 h, day max 22 = a full day; SPP Tuchola 25.20, 24 h 26.20), Odense Odinsbrygge has
/// night rates (day max 354.20, 24 h 338.80), Ostrów is paid only on Saturdays. So "Max day price" = the most a
/// (UTC) day costs at that day's prices — usually what 24 h from now costs, not always.
/// </summary>
public sealed class DayMaxScenario : IScenario
{
    public string Name => "day-max";
    public string Description => "Price curve 1–23 h vs \"Max day price\" vs a 24 h quote, with local/UTC midnight marked (SANDBOX_QUERIES). Read-only.";

    private static readonly string[] DefaultQueries =
        ["Chorzów", "Tromsø", "Fabryczna City", "Racibórz", "Lotnisko Chopina", "Dworzec", "SPP", "Stockholm", "Wien", "Biedronka"];

    private static readonly int[] Hours = [.. Enumerable.Range(1, 24)];

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var queries = Environment.GetEnvironmentVariable("SANDBOX_QUERIES") is { Length: > 0 } q
            ? q.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : DefaultQueries;
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var vehicles = await api.GetVehiclesAsync(ct);
        var car = vehicles.FirstOrDefault(v => v.IsDefault) ?? vehicles.First();
        var now = DateTimeOffset.UtcNow;
        run.Log($"now {now:u}; quotes for the default car {car.LicensePlate} (the price rows are its prices)");

        var seen = new HashSet<string>();
        foreach (var query in queries)
        {
            var hits = (await api.SearchAsync(new SearchQuery { Query = query, Size = 10, IsParking = true, IsCharging = false }, ct)).Spaces;
            foreach (var hit in hits.Where(h => seen.Add(h.Id)).Take(3))
            {
                try
                {
                    var details = await api.GetSpaceAsync(hit.Id, Hours, ct);
                    // The price section is the one whose every row is a price (as TariffTable.Read finds it).
                    var prices = details.Prices
                        .Select(s => s.Prices.Select(p => Money.TryParse(p.Price, out var m) ? m : (Money?)null).ToList())
                        .FirstOrDefault(s => s.Count > 0 && s.All(p => p is not null)) ?? [];
                    if (prices.Count == 0)
                    {
                        run.Log($"'{hit.Name}': no price rows");
                        continue;
                    }
                    // By position: the rows are the hours asked, in order; unsold (longest) hours are left out at the end.
                    var curve = Hours.Zip(prices, (h, p) => (Hour: h, Price: p!.Value)).ToList();
                    var dayMax = curve.FirstOrDefault(c => c.Hour == 24).Price;
                    var quote = await api.GetPriceAsync(new PriceQuery
                    {
                        SpaceId = hit.Id, LicensePlateId = car.Id, Duration = 24 * 60 * 60,
                        StartDate = UtcMillisecondsConverter.ToWire(now),
                    }, ct);

                    var zone = ParkingTimeZones.For(details.Coordinates);
                    var local = TimeZoneInfo.ConvertTime(now, zone);
                    var toLocalMidnight = (local.Date.AddDays(1) - local.DateTime).TotalHours;
                    var toUtcMidnight = (now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime).TotalHours;
                    var hours = curve.Where(c => c.Hour < 24).ToList();
                    var reach = hours.FirstOrDefault(c => !dayMax.IsZero && c.Price.Amount == dayMax.Amount).Hour;
                    var over = hours.FirstOrDefault(c => c.Price.Amount > dayMax.Amount).Hour;

                    run.Log($"'{hit.Name}' ({zone.Id}): day max {dayMax}, 24 h quote {quote.TotalPrice}" +
                            $"{(quote.Total.Amount == dayMax.Amount ? " (=)" : " (DIFFERENT)")}; cap reached at " +
                            $"{(reach > 0 ? $"{reach} h" : "—")}, first above it {(over > 0 ? $"{over} h" : "—")}; " +
                            $"local midnight at +{toLocalMidnight:0.0} h, UTC midnight at +{toUtcMidnight:0.0} h");
                    run.Log("  " + string.Join(" ", hours.Select(c => $"{c.Hour}:{c.Price.Amount:0.##}")));
                }
                catch (ApiException ex)
                {
                    run.Log($"'{hit.Name}': HTTP {(int)ex.StatusCode} {ApcoaFlowApiError.TryRead(ex)?.Code}");
                }
            }
        }
    }
}
