using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: read-only search for parkings that are free RIGHT NOW for the first vehicle: a dated 1 h quote at the first
/// hits of a few free-time queries, and for each free one how long it stays free (dated quotes of 90 min, 4 h and
/// 24 h). Nothing starts.
/// WHY: the live tests' write cycle needs a parking with a dated 0.00 quote (CLAUDE.md, "Test parkings" in
/// docs/API-NOTES.md). When Ostrów stops being free, or every Biedronka's free time is used up, this finds the next
/// candidate. Ported from the recon repo's area scan (enumerate_spaces.py + scan_quotes.py, 2026-11-27), kept small:
/// probe like a user, not a load test (≈ 30 parkings, one quote each, more only for the free ones).
/// FOUND (2026-11-27, recon scan of all 525 PL parkings): 72 show "Up to 1 hour" = 0.00, almost all Biedronka (1.5 h,
/// once per 4 h per parking); also Lidl Augustów (1.5 h), Piaseczno ul. Powstańców Warszawy 11cd (1.5 h), Parafia
/// Gdańsk ul. Wawelska 21 (15 min); Ostrów Wlkp. III is free all day except Saturday 06–15.
/// FOUND (2026-11-28, Saturday 23:36 Europe/Warsaw, first run): 20 parkings quoted, 13 free now. ≥ 24 h: Ostrów Wlkp.
/// III, Cmentarz Ostrów Wlkp. ul. Wysocka, Parafia Sosnowiec ul. Kościelna 1, Parafia Gdańsk ul. Wawelska 21
/// (post-pay; free at night, the recon table said 15 min); ≥ 4 h: Piaseczno ul. Powstańców Warszawy 11cd; ≥ 90 min:
/// six Biedronkas, Lidl Augustów, Lidl Poznań ul. Fabryczna 23; 1 h only: one "Lidl" (post-pay). Check a candidate in
/// daytime too before relying on it.
/// </summary>
public sealed class FreeCandidatesScenario : IScenario
{
    public string Name => "free-candidates";
    public string Description => "Parkings free right now for the test car, and for how long (quotes only). Read-only.";

    private static readonly string[] Queries = ["Targowiska", "Biedronka", "Lidl", "Parafia", "Piaseczno", "Ostrów"];
    private static readonly int[] LongerStays = [90, 240, 1440];

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var vehicle = (await api.GetVehiclesAsync(ct)).First();
        var seen = new HashSet<string>();
        var now = DateTimeOffset.UtcNow;
        var free = new List<string>();
        var quoted = 0;

        async Task<PriceQuote> Quote(string spaceId, int minutes) => await api.GetPriceAsync(new PriceQuery
        {
            SpaceId = spaceId, LicensePlateId = vehicle.Id, Duration = minutes * 60,
            StartDate = UtcMillisecondsConverter.ToWire(now),
        }, ct);

        foreach (var query in Queries)
        {
            var hits = (await api.SearchAsync(new SearchQuery { Query = query, Size = 10, IsParking = true, IsCharging = false }, ct)).Spaces;
            foreach (var hit in hits.Where(h => seen.Add(h.Id)).Take(5))
            {
                try
                {
                    quoted++;
                    var hour = await Quote(hit.Id, 60);
                    if (hour.Total.Amount != 0) continue;
                    var longest = 60;
                    foreach (var minutes in LongerStays)
                    {
                        if ((await Quote(hit.Id, minutes)).Total.Amount != 0) break;
                        longest = minutes;
                    }
                    free.Add($"{hit.Id} '{hit.Name}' code={hit.TariffCode}: free for at least {longest} min " +
                             $"({(hour.PrepaymentMode == "autoCharge" ? "pre-pay" : "post-pay")})");
                }
                catch (ApiException ex)
                {
                    run.Log($"{hit.Id} '{hit.Name}': HTTP {(int)ex.StatusCode} {ApcoaFlowApiError.TryRead(ex)?.Code}");
                }
            }
        }

        run.Log($"--- {quoted} parkings quoted at {now:u}; free right now for {vehicle.LicensePlate}: {free.Count} ---");
        foreach (var line in free) run.Log(line);
    }
}
