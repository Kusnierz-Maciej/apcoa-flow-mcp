using System.Diagnostics;
using System.Net;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using Refit;

namespace ApcoaFlowApiClient.Tests.Live;

/// <summary>
/// The saved parkings live tests may start a session on: free right now for the test car, checked right before each
/// use. One fixed test parking is a single point of failure, so this is a list, found with the sandbox
/// <c>free-time-candidates</c> (read-only scan of PL parkings by name, details + dated quotes). Update it when a run
/// warns that a saved parking changed or none was free.
/// </summary>
internal static class FreeTestParkings
{
    /// <param name="Id">The parking's id (the API's <c>spaceId</c>).</param>
    /// <param name="Name">The parking's name when it was saved (a rename is a warning).</param>
    /// <param name="FreeMinutes">How long it was free when saved: a shop's free window (it comes back after a cooldown
    /// once used), or the longest stay checked (1440) for parkings free all day.</param>
    public sealed record Saved(string Id, string Name, int FreeMinutes);

    /// <summary>A saved parking just checked to be free for the asked time.</summary>
    public sealed record Chosen(string Id, string Name, SpaceDetails Details);

    // Found 2026-11-29 (Sunday 17:00 Europe/Warsaw) with free-time-candidates: of 149 PL parkings matching shops,
    // shopping centres, churches and cemeteries, 128 pre-pay Biedronkas quoted 0.00 for their free window now and at
    // next week's Monday 03:25 (the nightly run), Wednesday 14:00 and Saturday 10:00 (1 h; Biedronka: "free session
    // every 4 hours" per parking). Saved: the six with another free window, and one 90-min parking per town for every
    // second town (spread over Poland). Not saved: church/cemetery parkings and Ostrów Wlkp. III (free only on some
    // days or hours) and post-pay parkings (their 0.00 quote is trusted when the session has an end time, Wawelska
    // 2026-11-29, but the list stays pre-pay by choice: charged at the start). Windows are the longest of 30/60/90/
    // 120/180/240 min quoted 0.00; "usual stay" is the details' defaultLengthOfStayInMinutes where it differs.
    public static readonly IReadOnlyList<Saved> All =
    [
        new("12727163-8f20-49d1-8a80-5108d7fe406a", "Biedronka Inowrocław ul. Szarych Szeregów 18", 60), // code 13818
        new("d2b07557-ceb6-448f-9345-817f60f1a17f", "Biedronka Szklarska Poręba ul. Kilińskiego 11", 60), // code 20627
        new("8036dae4-0014-4384-b286-859d6955a96d", "Biedronka Karpacz ul. Konstytucji 3-ego Maja 5", 60), // code 17499
        new("2285bc96-4b0c-4968-9be8-95905aac7320", "Biedronka Warszawa ul. Trakt Nadwiślański 14", 120), // code 23348, usual stay 150
        new("a0d729a2-14fd-4bd2-acfb-4995c9423acf", "Biedronka Zielona Góra ul. Rzeźniczaka 1", 180), // code 19422
        new("fceac131-9027-44a5-bfc2-13e53ba32581", "Biedronka Wrocław ul. Wróblewskiego 7a", 240), // code 17526, usual stay 90
        new("85ba7f38-b638-4baa-9d80-4d791998878e", "Biedronka Augustów ul. Przemysłowa 2", 90), // code 20676
        new("21d96421-b14b-4bfa-bfa0-d6a3574681b3", "Biedronka Olsztyn ul. Wilczyńskiego 4", 90), // code 20876
        new("224d31f6-ca69-4e8c-ac2e-627ca5e1120f", "Biedronka Malbork ul. Główna 2", 90), // code 20009
        new("48a7e491-5ee4-48a5-bb10-deb0abdb852d", "Biedronka Pruszcz Gdański ul. Skalskiego 1", 90), // code 17783
        new("3fd4536a-b3b2-4178-b3f3-78b00a7a90bf", "Biedronka Kowale ul. Zeusa 1", 90), // code 20753
        new("d5b8f4fd-bfac-4f06-a825-655ee4ff21f8", "Biedronka Banino ul. Borowiecka 2", 90), // code 17785
        new("9c1b14a3-8872-4f52-8787-084c74aa9db0", "Biedronka Jastarnia ul. Mickiewicza 125", 90), // code 22458
        new("4a296a76-caab-4cbc-ba34-cdcee96502e4", "Biedronka Reda ul. Obwodowa 27", 90), // code 22500
        new("2f0bf91e-dfb4-42ce-b243-fc2c96e8947a", "Biedronka Goleniów ul. Puszkina 1", 90), // code 17496
        new("93e565fe-233b-46be-8021-1263e0a2aa42", "Biedronka Łobez ul. Segala 7", 90), // code 20784
        new("44c967c2-cca1-46c4-acbd-f732e51a48b9", "Biedronka Koszalin ul. 4go Marca 33", 90), // code 17776
        new("7758c87c-910c-47ef-a6e9-3e25c94e940f", "Biedronka Starogard Gdański ul. Kościuszki 18", 90), // code 17827
        new("5b96e581-1765-41a0-a453-e27f3b81d1b9", "Biedronka Bydgoszcz ul. Szułczyńskiej 2", 90), // code 17813
        new("b968dbdd-b65e-40a6-8041-0e5ab96374b6", "Biedronka Jastrowie ul. Wojska Polskiego 31", 90), // code 17900
        new("0378fd9a-ff28-4def-b0cd-4471927beec1", "Biedronka Nowy Tomyśl ul. Komunalna 53", 90), // code 17787
        new("c2c18403-36af-431a-9797-5f0caabb670a", "Biedronka Poznań Os. B. Śmiałego 109", 90), // code 17815
        new("52f8bbbe-3b73-403e-8992-538272a6a28b", "Biedronka Wągrowiec ul. Bydgoska 9", 90), // code 17831
        new("d58d52d9-d126-407a-b145-ed55526e945b", "Biedronka Kórnik ul. Woźniaka 1", 90), // code 17788
        new("f80605b4-7284-4eb8-9f94-31366f26cc3c", "Biedronka Rawicz ul. Piłsudskiego 8", 90), // code 25209
        new("e71eb934-3767-42f3-8b91-7232f2fc0df1", "Biedronka Zielona Góra os. Pomorskie 5", 90), // code 17777
        new("6fe26207-63b7-47fc-aa4a-f66d15e351f1", "Biedronka Gorzów Wlkp. ul. Przemysłowa 57", 90), // code 20874
        new("29ebc46d-a0d4-4d0c-9f6f-db7e9770282b", "Biedronka Słubice ul. Wrocławska 9", 90), // code 17497
        new("6a5d2e3b-86d0-4401-8283-557a1b1d4414", "Biedronka Kamienna Góra ul. Waryńskiego 11a", 90), // code 19517
        new("862f31e5-2bb2-4a0e-9db5-68cc968ba985", "Biedronka Bolesławiec ul. Chrobrego 25", 90), // code 20857
        new("c548414c-493c-44ff-8dc8-007e4a9b9183", "Biedronka Strzegom ul. Paderewskiego 26", 90), // code 20626
        new("f6d7d36f-1fda-4610-bab9-75d92ed62e77", "Biedronka Opole ul. Ozimska 48", 90), // code 20875
    ];

    private static readonly HashSet<string> UsedUp = [];

    /// <summary>
    /// Call right after a session starts there: the parking's free time is spent for a while, so later tests in this
    /// run skip it. Process-wide (live tests never run in parallel).
    /// </summary>
    public static void MarkUsedUp(string id)
    {
        lock (UsedUp) UsedUp.Add(id);
    }

    private static bool IsUsedUp(string id)
    {
        lock (UsedUp) return UsedUp.Contains(id);
    }

    /// <summary>
    /// A saved parking free for <paramref name="freeFor"/> minutes for <paramref name="vehicle"/> right now. Tries the
    /// saved ones whose free time covers it, shortest first (the long ones stay for the tests that need them), and for
    /// each checks the details (still there, same name, a session can be started, not plate recognition) and a dated
    /// quote of 0.00 for the whole time. The caller can start right away: it gets only a parking that passed. One where
    /// this car parked in the last day (its free time is spent) is skipped with a log line; one that changed is a <see cref="LiveApi.Warn"/>.
    /// Either way it's marked used up, so later calls in the run don't ask again. None free: a warning and a failed
    /// test — update the list.
    /// </summary>
    public static async Task<Chosen> GetAsync(IApcoaFlowApi api, Vehicle vehicle, int freeFor)
    {
        var candidates = Candidates(All, freeFor, IsUsedUp);
        foreach (var saved in candidates)
        {
            SpaceDetails details;
            try { details = await api.GetSpaceAsync(saved.Id); }
            catch (ApiException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                WarnGone(saved, ex);
                continue;
            }
            if (!string.Equals(details.Name, saved.Name, StringComparison.Ordinal))
                LiveApi.Warn($"Saved free test parking {saved.Id} is now called '{details.Name}' (saved as '{saved.Name}'); update FreeTestParkings.");
            if (details.CtaButtonType != "startParking" || details.SessionsStartAutomatically)
            {
                LiveApi.Warn($"Sessions can't be started at saved free test parking '{details.Name}' any more " +
                             $"(cta {details.CtaButtonType}, plate recognition {details.SessionsStartAutomatically}); remove it from FreeTestParkings.");
                MarkUsedUp(saved.Id);
                continue;
            }

            var quote = await LiveApi.QuoteAsync(api, saved.Id, vehicle.Id, freeFor);
            if (quote.IsZero)
            {
                Console.Error.WriteLine($"[live] free test parking: '{details.Name}' ({saved.Id}), free for {freeFor} min.");
                return new Chosen(saved.Id, details.Name, details);
            }

            if (await UsedRecentlyAsync(api, details.Name, vehicle.LicensePlate))
                Console.Error.WriteLine($"[live] skipping '{details.Name}': its free time is spent for {vehicle.LicensePlate} (it parked there in the last day) ({quote} for {freeFor} min).");
            else
                LiveApi.Warn($"Saved free test parking '{details.Name}' ({saved.Id}) quotes {quote} for {freeFor} min, not 0.00 " +
                             $"(saved as free for {saved.FreeMinutes} min); update FreeTestParkings.");
            MarkUsedUp(saved.Id);
        }

        LiveApi.Warn($"No saved free test parking is free for {freeFor} min right now ({candidates.Count} tried); " +
                     "refresh FreeTestParkings with the sandbox free-time-candidates.");
        Assert.Fail($"No free test parking for {freeFor} min (see the warning).");
        throw new UnreachableException();
    }

    /// <summary>
    /// Any saved parking that still exists, picked at random, for read-only tests that need a real parking but not a
    /// free one (search by location code, distance, price rows). A gone one is a warning and the next is tried.
    /// </summary>
    public static async Task<Chosen> AnyAsync(IApcoaFlowApi api)
    {
        foreach (var saved in All.Where(s => !IsGone(s.Id)).OrderBy(_ => Random.Shared.Next()))
        {
            try
            {
                var details = await api.GetSpaceAsync(saved.Id);
                return new Chosen(saved.Id, details.Name, details);
            }
            catch (ApiException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                WarnGone(saved, ex);
            }
        }
        Assert.Fail("None of the saved free test parkings exists any more; refresh FreeTestParkings.");
        throw new UnreachableException();
    }

    private static readonly HashSet<string> Gone = [];

    private static bool IsGone(string id)
    {
        lock (Gone) return Gone.Contains(id);
    }

    // A saved parking the API doesn't know any more: warned once per run, then skipped by GetAsync and AnyAsync.
    private static void WarnGone(Saved saved, ApiException ex)
    {
        lock (Gone) Gone.Add(saved.Id);
        MarkUsedUp(saved.Id);
        LiveApi.Warn($"Saved free test parking {saved.Id} '{saved.Name}' is gone (HTTP {(int)ex.StatusCode}); remove it from FreeTestParkings.");
    }

    /// <summary>The saved parkings to try for <paramref name="freeFor"/>, shortest free time first, used-up ones left out.</summary>
    internal static List<Saved> Candidates(IEnumerable<Saved> saved, int freeFor, Func<string, bool> isUsedUp) =>
        saved.Where(s => s.FreeMinutes >= freeFor && !isUsedUp(s.Id)).OrderBy(s => s.FreeMinutes).ToList();

    // Why a saved parking isn't free for the car now: this car parked there within the last day (the account's
    // history, live, not cached; the list has the parking's name and the plate, not ids) — a shop's free time is once
    // per 4 h per parking and per car (2026-11-29: after ABC12345 used it at three Biedronkas, a second car still
    // quoted 0.00 there). The price rows can't tell: they show the default car's prices. Otherwise it changed.
    private static async Task<bool> UsedRecentlyAsync(IApcoaFlowApi api, string name, string plate)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var history = await api.GetSessionsHistoryAsync(size: 20);
        return history.Any(h => string.Equals(h.SpaceName, name, StringComparison.Ordinal)
                                && string.Equals(h.LicensePlate, plate, StringComparison.OrdinalIgnoreCase)
                                && (h.EndDate ?? DateTimeOffset.UtcNow) >= since);
    }
}
