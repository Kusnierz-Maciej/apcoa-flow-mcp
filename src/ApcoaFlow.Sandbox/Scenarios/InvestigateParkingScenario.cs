using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: everything read-only about one parking (<c>SANDBOX_PARKING_ID</c>, the API's space id): details plain and with
/// price rows for hours 1–6 and 24 (rows, rules text), its payment methods, dated quotes for the test car from 15 min to
/// 4 h starting now, and 1-hour quotes starting on each day of next week at 10:00 and 22:00 in the parking's time zone
/// (does a quote honour a future start date, so weekday prices can be read?). Nothing starts.
/// With several cars, a 30-min quote for each (is spent free time per account or per car?).
/// WHY: checking a saved free test parking or a candidate by hand, and the weekday-pricing question (user, 2026-11-29).
/// FOUND (2026-11-29): a future StartDate is priced for that day — Ostrów Wlkp. III 1 h next Saturday 10:00 = PLN 3.00
/// (its rules: paid Saturday 06–15), 0.00 on other days; Parafia Sosnowiec / Gdańsk Cieszyńskiego, Cmentarz Ostrów
/// 0.00 on Sunday, 3–4 PLN weekdays 10:00 (Sosnowiec and the cemetery free at 22:00 too), as their rules text says. Parafia Gdańsk ul. Wawelska 21
/// (post-pay) quotes 0.00 for every stay on every day although its rules say "15 min free, then 3 PLN per started
/// hour" (unverified: needs a paid session). Biedronka: free window every day (Kopijników 90 min then 2.00).
/// FOUND (2026-11-29, second car DEF56789 added as default): free time is per car — at Inowrocław, Augustów and
/// Szklarska Poręba (used by ABC12345 today) DEF56789 quotes 0.00, ABC12345 2–30 PLN; the price rows follow the
/// default car (0.00 again). The vehicles list now starts with the default car.
/// </summary>
public sealed class InvestigateParkingScenario : IScenario
{
    public string Name => "investigate-parking";
    public string Description => "One parking (SANDBOX_PARKING_ID): details, price rows, payment methods, quotes now and on each weekday. Read-only.";

    private static readonly int[] Stays = [15, 30, 60, 90, 91, 120, 180, 240];

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var id = Environment.GetEnvironmentVariable("SANDBOX_PARKING_ID");
        if (string.IsNullOrWhiteSpace(id))
        {
            run.Log("Set SANDBOX_PARKING_ID to the parking's id (a GUID, from find_parkings or free-time-candidates).");
            return;
        }
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var vehicles = await api.GetVehiclesAsync(ct);
        var vehicle = vehicles.First();
        run.Log("vehicles (first = the test car): " + string.Join(", ", vehicles.Select(v => $"{v.LicensePlate} {v.Id}{(v.IsDefault ? " (default)" : "")}")));
        var now = DateTimeOffset.UtcNow;

        var details = await api.GetSpaceAsync(id, ct: ct);
        var zone = ParkingTimeZones.For(details.Coordinates);
        run.Log($"'{details.Name}' code {details.TariffCode}, zone {zone.Id}, cta {details.CtaButtonType}, auto-start " +
                $"{details.SessionsStartAutomatically}, usual stay {details.DefaultLengthOfStayInMinutes}, max {details.MaxDuration}");
        foreach (var section in details.Prices)
        {
            run.Log($"section '{section.SectionName}': " + string.Join(" · ", section.Prices.Select(p => $"{p.Label} {p.Price}")));
            if (!string.IsNullOrWhiteSpace(section.Description)) run.Log($"  rules: {section.Description}");
        }
        var rows = await api.GetSpaceAsync(id, [1, 2, 3, 4, 5, 6, 24], ct);
        run.Log("price rows 1–6, 24 h: " + string.Join(" · ", rows.Prices.SelectMany(s => s.Prices).Select(p => $"{p.Label} {p.Price}")));

        var methods = await api.GetPaymentMethodsAsync(id, ct);
        run.Log("payment methods: " + string.Join(", ", methods.Select(m => $"{m.Id}{(m.IsDefault ? " (default)" : "")}")));

        async Task<string> Quote(DateTimeOffset start, int minutes, Vehicle? car = null)
        {
            car ??= vehicle;
            try
            {
                var q = await api.GetPriceAsync(new PriceQuery
                {
                    SpaceId = id, LicensePlateId = car.Id, Duration = minutes * 60, StartDate = UtcMillisecondsConverter.ToWire(start),
                }, ct);
                return $"{q.TotalPrice} ({q.PrepaymentMode}, startDate {q.StartDate?.ToString("u") ?? "null"})";
            }
            catch (ApiException ex)
            {
                return $"HTTP {(int)ex.StatusCode} {ApcoaFlowApiError.TryRead(ex)?.Code}";
            }
        }

        foreach (var minutes in Stays)
            run.Log($"now +{minutes,4} min: {await Quote(now, minutes)}");

        // Is a shop's spent free time per account or per car? The same 30-min quote for every registered car.
        foreach (var car in vehicles)
            run.Log($"now +  30 min for {car.LicensePlate}: {await Quote(now, 30, car)}");

        var localToday = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var day = 1; day <= 7; day++)
        foreach (var hour in new[] { 10, 22 })
        {
            var local = localToday.AddDays(day).AddHours(hour);
            var start = new DateTimeOffset(local, zone.GetUtcOffset(local));
            run.Log($"{start:ddd yyyy-MM-dd HH:mm zzz} +60 min: {await Quote(start, 60)}");
        }
    }
}
