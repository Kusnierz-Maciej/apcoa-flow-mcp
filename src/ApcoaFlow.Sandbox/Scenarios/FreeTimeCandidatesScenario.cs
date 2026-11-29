using System.Text.RegularExpressions;
using ApcoaFlow.Sandbox.Dumping;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Models.Promotion;
using ApcoaFlowApiClient.Models.Tariff;
using ApcoaFlowApiClient.ParkingData;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: READ-ONLY scan of Polish parkings whose name matches <c>SANDBOX_NAME_REGEX</c> (default: shopping
/// centres — "Centrum Handlowe", "CH ", "Galeria", "Park Handlowy", …). For each: the bookable lot, its
/// applicable offers, and — when an offer gives free time — a 60-min quote without and with that offer.
/// Prints a summary of the parkings whose promo quotes 0.00. Starts / extends / stops NOTHING.
///
/// WHY: 616319 (the live tests' free base-tariff parking) quoted 5.00 PLN for 5 min on 2026-11-29, so the
/// tests need new test parkings. Shopping centres often give a few free hours (found by the user:
/// 10320 Centrum Handlowe Dobczyce, FREE180min).
///
/// Run: <c>dotnet run --project src/ApcoaFlow.Sandbox -- free-time-candidates</c>
/// </summary>
public sealed class FreeTimeCandidatesScenario : IScenario
{
    public string Name => "free-time-candidates";
    public string Description => "Read-only: PL shopping-centre parkings (SANDBOX_NAME_REGEX) with a free-time offer, 60-min quotes.";

    private const string DefaultPattern = @"centrum handlowe|^ch |galeria|park handlowy|retail park|pawilon handlowy";

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var data = services.GetRequiredService<IApcoaParkingDataSource>();
        var pattern = new Regex(Environment.GetEnvironmentVariable("SANDBOX_NAME_REGEX") ?? DefaultPattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var consumer = await api.GetConsumerAsync(ct: ct);
        var plate = consumer.VehicleInformationResponses.FirstOrDefault(v => v.IsDefault == 1)?.VehicleNumber
                    ?? consumer.VehicleInformationResponses.First().VehicleNumber;

        var all = await data.GetAllForCountryAsync("PL", ct);
        var matches = all.Where(p => pattern.IsMatch(p.DisplayName ?? "")).ToList();
        run.Log($"{matches.Count} of {all.Count} PL parkings match /{pattern}/");

        var free = new List<string>();
        foreach (var p in matches)
        {
            var who = $"[{p.Id}] '{p.DisplayName}' {p.City}";
            try
            {
                var lots = await api.GetParkingLotsAsync(p.Id, ct: ct);
                var lot = lots.FirstOrDefault(l => l.LotId is not null && l.PrimaryTariffId is not null);
                if (lot?.LotId is null || lot.PrimaryTariffId is null) { run.Log($"skip {who}: no bookable lot."); continue; }
                var lotId = lot.LotId.Value;
                var tariffId = lot.PrimaryTariffId.Value;

                var offers = await api.GetApplicableOffersAsync(new ApplicableOffersRequest
                {
                    ParkingLot = lotId, Identifier = plate, Company = "PL",
                }, ct);
                var offer = offers.FirstOrDefault(o => o.IsActiveFreeTime && !string.IsNullOrWhiteSpace(o.PromotionName));
                if (offer is null) { run.Log($"skip {who}: no free-time offer ({offers.Count} offers)."); continue; }

                var now = DateTimeOffset.UtcNow;
                var window = TimeSpan.FromMinutes(60);
                var basis = await api.GetTariffBreakdownAsync(TariffBreakdownQuery.For(
                    lotId, tariffId, now, window, plate, consumerUserId: consumer.Id), ct);
                var promo = await api.GetTariffBreakdownAsync(TariffBreakdownQuery.For(
                    lotId, tariffId, now, window, plate,
                    promotionId: offer.PromotionId, discountName: offer.PromotionName,
                    offerDiscountType: "PROMOTION", consumerUserId: consumer.Id), ct);
                var usage = string.Join(",", offer.PromotionResponseList.Select(x => $"{x.UsageType}/{x.UsageLimit}"));
                var line = $"{who} lot={lotId} tariff={tariffId} offer='{offer.Name}' promo='{offer.PromotionName}' " +
                           $"freeWindow={offer.FreeWindow} usage={usage} 60min base={basis.TotalPayablePln:0.00} promo={promo.TotalPayablePln:0.00}";
                run.Log(line);
                if (promo.IsFree) free.Add(line);
            }
            catch (ApiException ex) when ((int)ex.StatusCode is 400 or 404 or 422)
            {
                run.Log($"skip {who}: HTTP {(int)ex.StatusCode}.");
            }
            catch (ApiException ex) when (ex.InnerException is not null && ex.IsSuccessStatusCodeLike())
            {
                // One parking's response the client can't read (e.g. a null field) — skip it, keep scanning.
                run.Log($"skip {who}: unreadable response ({ex.InnerException.GetType().Name}: {ex.InnerException.Message}).");
            }
        }

        run.Log($"───── {free.Count} parkings with a free 60 min via promo ─────");
        foreach (var l in free) run.Log(l);
    }
}

internal static class ApiExceptionExtensions
{
    public static bool IsSuccessStatusCodeLike(this ApiException ex) => (int)ex.StatusCode is >= 200 and < 300;
}
