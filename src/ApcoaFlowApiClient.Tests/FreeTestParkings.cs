using ApcoaFlowApiClient.Models.Promotion;
using ApcoaFlowApiClient.Models.Session;
using ApcoaFlowApiClient.Models.Tariff;
using Refit;

namespace ApcoaFlowApiClient.Tests;

/// <summary>A saved test parking: free through a free-time promotion for <see cref="FreeWindow"/>.</summary>
internal sealed record SavedFreeParking(int ParkingId, string Name, TimeSpan FreeWindow, string PromotionName);

/// <summary>A parking checked right now: free for the requested time, with the ids a start needs.</summary>
internal sealed record FreeTestParking(
    int ParkingId, string Name, int LotId, int TariffId, Offer Promo, TimeSpan FreeWindow);

/// <summary>
/// Test parkings that are free through a free-time promotion (shopping centres: "Centrum Handlowe", "CH",
/// "Galeria", "Park Handlowy"). The base tariff of each one CHARGES; only the promotion makes it free, and
/// most promotions are limited (per person / per plate, with a reuse cooldown — the code suffix, e.g.
/// "4H", "6H", "1D", "2XDAY"). So the list holds many parkings with DIFFERENT promotion codes, and
/// <see cref="GetAsync"/> checks each one right before use and moves on when one isn't free right now.
///
/// Found 2026-11-29 with the sandbox scenario <c>free-time-candidates</c> (all quoted 0.00 for 60 min via
/// the promotion, base tariff 1.00–5.00 PLN); 10320 Dobczyce was found by the user. Re-run that scenario
/// to refresh the list when the run details show a WARNING for many of them.
///
/// Use: under 2 h → a single start/stop; 2 h or more → start / extend / stop. After starting a session on
/// one, call <see cref="MarkUsedUp"/>: its promotion is spent for a while, so the next test gets another one.
/// </summary>
internal static class FreeTestParkings
{
    // Parkings whose free time a test in THIS run has spent (process-wide; live tests run serially). Not account
    // data: it only stops two consecutive tests from picking the same parking.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> UsedUp = new();

    /// <summary>
    /// Marks a parking as used up for the rest of this test run, so <see cref="GetAsync"/> won't return it again.
    /// Call it as soon as a session has started there (before anything that can fail).
    /// </summary>
    public static void MarkUsedUp(int parkingId) => UsedUp.TryAdd(parkingId, 0);

    public static readonly IReadOnlyList<SavedFreeParking> All =
    [
        // ── 60–90 min: single start/stop ─────────────────────────────────────────────────────────────
        new(10540, "Galeria Kolorowa Żywiec os. 700-lecia 9", TimeSpan.FromMinutes(60), "FREE60MIN1_2XDAY"),
        new(8386, "CH Tauzen Park Katowice ul. Ułańska 9a", TimeSpan.FromMinutes(60), "FRE60MIN07"),
        new(36923, "Galeria NaCl Wieliczka ul. Piłsudskiego 73", TimeSpan.FromMinutes(60), "FREE60MIN11"),
        new(10587, "CH Kapitol Łańcut ul. Mickiewicza 10", TimeSpan.FromMinutes(60), "FREE60MIN12"),
        new(45015, "CH Atut Kraków ul. Grażyny 4", TimeSpan.FromMinutes(60), "FRE60MIN10"),
        new(5752, "CH Skawina ul. 29 Listopada 21", TimeSpan.FromMinutes(60), "FREE60MIN03"),
        new(6134, "Galeria Kupiecka Oczko Myszków ul. Kościuszki 12", TimeSpan.FromMinutes(60), "FREE60MIN05"),
        new(8782, "Park handlowy Mielec ul. Sienkiewicza 12", TimeSpan.FromMinutes(60), "FRE60MIN09"),
        new(8543, "CH Fairway Toruń ul. Reja 15", TimeSpan.FromMinutes(60), "FRE60MIN08"),
        new(10048, "Galeria Elitt Warszawa ul. Syta 120", TimeSpan.FromMinutes(60), "FREE60MIN6H"),
        new(10487, "CH Gdańsk ul. Nieborowska 8", TimeSpan.FromMinutes(60), "FREE60MIN1_3H"),
        new(9954, "Galeria Kamienia Rybnik ul. Kotucza 36", TimeSpan.FromMinutes(90), "FREE90MIN4V2"),
        new(10432, "CH Limanowa ul. Tarnowska 9", TimeSpan.FromMinutes(90), "FREE90MIN2"),
        new(303170, "Galeria Gorlicka Gorlice ul. Ogrodowa 6", TimeSpan.FromMinutes(90), "FREE90MIN1_12H"),
        new(176639, "Pawilon Handlowy Rzeszów al. Rejtana 51", TimeSpan.FromMinutes(90), "FREE90MIN_6H"),
        new(6142, "CH Verus Gdańsk ul. Cieszyńskiego 1", TimeSpan.FromMinutes(90), "FREE90MINV2"),

        // ── 2–3 h: start / extend / stop ────────────────────────────────────────────────────────────
        new(9414, "Park Handlowy Wieliczka ul. Reformacka 26", TimeSpan.FromMinutes(120), "FREE120MIN"),
        new(9743, "CH Atut Kraków ul. Agatowa 31", TimeSpan.FromMinutes(120), "FREE120MIN4H"),
        new(10238, "Galeria Europa II Nowy Sącz", TimeSpan.FromMinutes(120), "FREE120MIN5H"),
        new(10270, "Galeria Nowy Świat Rzeszów ul. Krakowska 20", TimeSpan.FromMinutes(120), "FREE120MIN6H"),
        new(238902, "Galeria Wesoła 71 Żywiec", TimeSpan.FromMinutes(120), "FREE120MIN1_2XDAY"),
        new(9998, "CH Ferio Gaj Wrocław ul. Świeradowska 51", TimeSpan.FromMinutes(120), "FREE120MIN4HPL3"),
        new(8798, "CH Swoja Olimpia Wrocław ul. Swojczycka 69", TimeSpan.FromMinutes(120), "FREE120PL2MIN4H"),
        new(9953, "CH Korej Radom ul. Wernera 10", TimeSpan.FromMinutes(120), "FREE120MIN12H"),
        new(10320, "Centrum Handlowe Dobczyce ul. Zarabie 6j", TimeSpan.FromMinutes(180), "FREE180min"),
        new(403769, "Galeria Rzeszów al. Piłsudskiego 44", TimeSpan.FromMinutes(180), "FREE180_MIN3_6H"),
        new(477314, "Galeria Wiślanka Żory ul. Katowicka 10", TimeSpan.FromMinutes(180), "FREE180_MIN3_6H_LP"),
        new(9238, "Park Handlowy Siedlce ul. Partyzantów 16", TimeSpan.FromMinutes(180), "FREE180MIN6H"),
        new(10102, "Galeria Szperk Kosakowo ul. Pułkownika 338", TimeSpan.FromMinutes(180), "FREE180_MIN_5H_V6"),
        new(10523, "Galeria Wołomin ul. Geodetów 2", TimeSpan.FromMinutes(180), "FREE180MIN1D"),
    ];

    /// <summary>
    /// Returns a saved parking that is free for <paramref name="freeFor"/> right now, preferring the SHORTEST
    /// free window that covers it (so the rarer, longer ones stay for the tests that need them). For each
    /// candidate, in that order: parking details (it still exists, same name), its bookable lot, its applicable
    /// offers (the saved promotion still there, same free window), promotion/validate, and a quote of
    /// <paramref name="freeFor"/> with the promotion that must be 0.00. Anything that differs from the saved
    /// entry is reported with <see cref="LiveApi.Warn"/> (shown in the run details). Parkings marked with
    /// <see cref="MarkUsedUp"/> in this run are skipped. Null when none is free.
    /// </summary>
    public static async Task<FreeTestParking?> GetAsync(
        IApcoaFlowApi api, int consumerId, string plate, TimeSpan freeFor, Action<string> log)
    {
        var candidates = All
            .Where(p => p.FreeWindow >= freeFor && !UsedUp.ContainsKey(p.ParkingId))
            .OrderBy(p => p.FreeWindow)
            .ToList();
        log($"looking for a test parking free for {freeFor.TotalMinutes:0} min ({candidates.Count} saved candidates, " +
            $"{UsedUp.Count} used up in this run)…");

        foreach (var saved in candidates)
        {
            var who = $"test parking {saved.ParkingId} '{saved.Name}'";
            try
            {
                var found = await CheckAsync(api, saved, consumerId, plate, freeFor, who, log);
                if (found is not null)
                {
                    log($"using {who}: {found.Promo.PromotionName} free for {found.FreeWindow.TotalMinutes:0} min " +
                        $"(lot {found.LotId}, tariff {found.TariffId}).");
                    return found;
                }
            }
            catch (ApiException ex) when ((int)ex.StatusCode is 400 or 404 or 422)
            {
                LiveApi.Warn($"{who}: lookup rejected (HTTP {(int)ex.StatusCode}) — check it, or remove it from FreeTestParkings.");
            }
        }

        LiveApi.Warn($"no saved test parking is free for {freeFor.TotalMinutes:0} min right now — refresh FreeTestParkings " +
                     "(sandbox scenario free-time-candidates).");
        return null;
    }

    private static async Task<FreeTestParking?> CheckAsync(
        IApcoaFlowApi api, SavedFreeParking saved, int consumerId, string plate, TimeSpan freeFor,
        string who, Action<string> log)
    {
        var details = await api.GetParkingAsync(saved.ParkingId);
        if (!string.Equals(details.Name, saved.Name, StringComparison.Ordinal))
            LiveApi.Warn($"{who}: now named '{details.Name}' — update FreeTestParkings.");

        var lots = await api.GetParkingLotsAsync(saved.ParkingId);
        var lot = lots.FirstOrDefault(l => l.LotId is not null && l.PrimaryTariffId is not null);
        if (lot?.LotId is null || lot.PrimaryTariffId is null)
        {
            LiveApi.Warn($"{who}: no bookable lot any more — remove it from FreeTestParkings.");
            return null;
        }
        var lotId = lot.LotId.Value;
        var tariffId = lot.PrimaryTariffId.Value;

        var promo = await FreeTimeOfferAsync(api, lotId, plate);
        if (promo is null)
        {
            // A promotion this account/car has spent (limit reached, in its cooldown) is simply missing from its
            // offers (observed 2026-11-29 right after a test used it), so a missing offer isn't proof it's gone.
            // per_license_plate: a plate that has never parked still gets it. per_person: hidden for the whole
            // account, any plate — so also check whether this account parked here in the last day.
            if (await FreeTimeOfferAsync(api, lotId, UnusedPlate) is { } forOthers)
            {
                log($"skip {who}: {forOthers.PromotionName} spent for {plate} (offered to other plates) — try later.");
                return null;
            }
            if (await ParkedHereRecentlyAsync(api, saved.ParkingId) is { } lastVisit)
            {
                log($"skip {who}: no offer for this account, which parked here at {lastVisit:u} — promotion " +
                    $"{saved.PromotionName} probably spent; try later.");
                return null;
            }
            LiveApi.Warn($"{who}: no free-time promotion any more, not even for other plates (saved {saved.PromotionName}, " +
                         $"{saved.FreeWindow.TotalMinutes:0} min) — it is no longer free; remove it from FreeTestParkings.");
            return null;
        }

        var window = promo.FreeWindow ?? TimeSpan.Zero;
        if (window != saved.FreeWindow || promo.PromotionName != saved.PromotionName)
            LiveApi.Warn($"{who}: free time changed — now {promo.PromotionName} {window.TotalMinutes:0} min, saved " +
                         $"{saved.PromotionName} {saved.FreeWindow.TotalMinutes:0} min; update FreeTestParkings.");
        if (window < freeFor)
        {
            log($"skip {who}: free for {window.TotalMinutes:0} min, need {freeFor.TotalMinutes:0}.");
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var validate = await api.ValidatePromotionAsync(new ValidatePromotionRequest
        {
            ConsumerID = consumerId,
            VehicleNumber = plate,
            PromotionName = promo.PromotionName!,
            Company = "PL",
            ParkingLot = lotId,
            StartTime = now,
            DurationValue = freeFor,
        });
        if (!validate.IsSuccessStatusCode)
        {
            // Usually the promotion's per-person / per-plate limit (used recently) — expected, not a warning.
            log($"skip {who}: promotion {promo.PromotionName} not usable now (HTTP {(int?)validate.StatusCode}: " +
                $"{(validate.Error as ApiException)?.Content}).");
            return null;
        }

        var quote = await QuoteAsync(api, lotId, tariffId, promo, now, freeFor, plate, consumerId);
        if (!quote.IsFree)
        {
            log($"skip {who}: {freeFor.TotalMinutes:0} min with {promo.PromotionName} quotes " +
                $"{quote.TotalPayablePln:0.00} {quote.CurrencyCode}.");
            return null;
        }

        return new FreeTestParking(saved.ParkingId, details.Name, lotId, tariffId, promo, window);
    }

    /// <summary>A made-up plate that has never parked — read-only offer lookups only (never used to start).</summary>
    private const string UnusedPlate = "KR 1TEST9";

    private static async Task<Offer?> FreeTimeOfferAsync(IApcoaFlowApi api, int lotId, string plate)
    {
        var offers = await api.GetApplicableOffersAsync(new ApplicableOffersRequest
        {
            ParkingLot = lotId, Identifier = plate, Company = "PL",
        });
        return offers.FirstOrDefault(o => o.IsActiveFreeTime && !string.IsNullOrWhiteSpace(o.PromotionName));
    }

    /// <summary>Check-in time of this account's latest session at the parking within the last day, if any.</summary>
    private static async Task<DateTimeOffset?> ParkedHereRecentlyAsync(IApcoaFlowApi api, int parkingId)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var recent = await api.GetParkingSessionsAsync(new ParkingSessionV2Query { Status = "COMPLETED", PageSize = 30 });
        return recent.Where(s => s.ParkingId == parkingId && s.CheckinTime >= since)
            .Select(s => (DateTimeOffset?)s.CheckinTime).Max();
    }

    /// <summary>A price quote for <paramref name="window"/> from <paramref name="checkIn"/>, with the promotion.</summary>
    public static Task<TariffBreakdown> QuoteAsync(
        IApcoaFlowApi api, int lotId, int tariffId, Offer promo, DateTimeOffset checkIn, TimeSpan window,
        string plate, int consumerId) =>
        api.GetTariffBreakdownAsync(TariffBreakdownQuery.For(
            lotId, tariffId, checkIn, window, plate,
            promotionId: promo.PromotionId,
            discountName: promo.PromotionName,
            offerDiscountType: "PROMOTION",
            consumerUserId: consumerId));
}
