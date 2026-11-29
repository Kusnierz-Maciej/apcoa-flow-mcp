using System.Text.RegularExpressions;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: read-only scan for the live tests' saved free test parkings. Takes every Polish map pin whose name matches
/// <c>SANDBOX_NAME_REGEX</c> (default: shopping centres, shops with free time, church and cemetery parkings), reads its
/// details (can a session be started, plate recognition, usual stay) and for those that can be started gets dated
/// quotes for the test car (30 min, then longer while free), then 1-hour quotes starting at next week's Monday 03:25
/// (the nightly run), Wednesday 14:00 and Saturday 10:00: a future StartDate is priced for that day. Prints the free
/// ones as <c>FreeTestParkings</c> entries; <c>NOT EVERY DAY</c> and <c>POST-PAY</c> ones are commented out (don't
/// save them). Nothing starts.
/// WHY: one fixed test parking is a single point of failure (1.x, 2026-11-29: its only free parking started charging
/// and the nightly run failed). The live tests pick from a saved list instead, shortest free window first.
/// FOUND (2026-11-29, Sunday 17:00): 525 PL pins, 149 match (128 Biedronka; 4 CH, 1 Galeria, 2 Lidl, 1 Kaufland — none
/// free), 134 free now: Biedronka 60 min (3), 90 (122), 120, 180, 240 (one each); churches and a cemetery 240 min and
/// Ostrów Wlkp. III / Parafia Gdańsk ul. Wawelska 21 all day. The weekday quotes showed the churches, the cemetery and
/// Ostrów paid on weekdays or Saturday (free only on Sundays / at night), Wawelska post-pay: 128 Biedronkas left, free
/// every day. 32 saved. Right after a free session, the parking's quote AND its 1-hour price row were paid (the rows
/// are the default car's prices); another Biedronka stayed free (once per 4 h per parking and per car). Quotes here are
/// for the first registered car (the default).
/// </summary>
public sealed class FreeTimeCandidatesScenario : IScenario
{
    public string Name => "free-time-candidates";
    public string Description => "Scans PL parkings by name for free time (details + dated quotes); prints FreeTestParkings entries. Read-only.";

    private const string DefaultPattern =
        @"centrum handlowe|\bCH\b|galeria|park handlowy|biedronka|lidl|kaufland|netto|dino|stokrotka|parafia|cmentarz|ko[sś]ci[oó]ł|targowisk";

    private static readonly int[] Stays = [30, 60, 90, 120, 180, 240, 1440];

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var pattern = new Regex(Environment.GetEnvironmentVariable("SANDBOX_NAME_REGEX") is { Length: > 0 } p ? p : DefaultPattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var limit = int.TryParse(Environment.GetEnvironmentVariable("SANDBOX_LIMIT"), out var l) ? l : 200;
        var vehicle = (await api.GetVehiclesAsync(ct)).First();
        var now = DateTimeOffset.UtcNow;

        var pins = await api.GetSpacesByBoundingBoxAsync(new BoundingBoxQuery
        {
            SwLatitude = 49.0, SwLongitude = 14.1, NeLatitude = 54.9, NeLongitude = 24.2, Zoom = 6,
        }, ct);
        var all = pins.Where(x => pattern.IsMatch(x.Name)).ToList();
        var matches = all.Take(limit).ToList();
        run.Log($"{pins.Count} pins in PL, {all.Count} match /{pattern}/, checking {matches.Count}; car {vehicle.LicensePlate}; now {now:u}");
        foreach (var group in all.GroupBy(x => x.Name.Split(' ', 2)[0]).OrderByDescending(g => g.Count()))
            run.Log($"  {group.Key}: {group.Count()}");

        async Task<PriceQuote> QuoteAt(string id, int minutes, DateTimeOffset start) => await api.GetPriceAsync(new PriceQuery
        {
            SpaceId = id, LicensePlateId = vehicle.Id, Duration = minutes * 60, StartDate = UtcMillisecondsConverter.ToWire(start),
        }, ct);
        async Task<Money> Quote(string id, int minutes) => (await QuoteAt(id, minutes, now)).Total;

        // Starts next week (Europe/Warsaw): the nightly contract run (Monday 03:25), a weekday afternoon, Saturday morning.
        var warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        var today = TimeZoneInfo.ConvertTime(now, warsaw).Date;
        var toMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var monday = today.AddDays(toMonday == 0 ? 7 : toMonday);
        DateTimeOffset At(DateTime local) => new(local, warsaw.GetUtcOffset(local));
        var weekdayStarts = new[] { At(monday.AddHours(3).AddMinutes(25)), At(monday.AddDays(2).AddHours(14)), At(monday.AddDays(5).AddHours(10)) };

        var free = new List<(int Minutes, string Line)>();
        int notStartable = 0, auto = 0, missing = 0, paid = 0;
        foreach (var pin in matches)
        {
            try
            {
                var details = await api.GetSpaceAsync(pin.Id, ct: ct);
                if (details.CtaButtonType != "startParking") { notStartable++; continue; }
                if (details.SessionsStartAutomatically) { auto++; continue; }

                var longest = 0;
                foreach (var minutes in Stays)
                {
                    if (!(await Quote(pin.Id, minutes)).IsZero) break;
                    longest = minutes;
                }
                if (longest == 0)
                {
                    paid++;
                    continue;
                }
                // Free every day? The free time quoted at the weekday starts (30 min is what the session test needs).
                var paidAt = new List<string>();
                var postPay = false;
                foreach (var start in weekdayStarts)
                {
                    var q = await QuoteAt(pin.Id, Math.Min(longest, 60), start);
                    postPay |= q.PrepaymentMode != "autoCharge";
                    if (!q.Total.IsZero) paidAt.Add($"{start:ddd HH:mm} {q.Total}");
                }
                var tag = postPay ? "POST-PAY " : paidAt.Count > 0 ? "NOT EVERY DAY " : "";
                var line = $"{(tag.Length > 0 ? "// " + tag : "")}new(\"{pin.Id}\", \"{details.Name}\", {longest}), // code {details.TariffCode}, " +
                           $"usual stay {details.DefaultLengthOfStayInMinutes?.ToString() ?? "-"}" +
                           (paidAt.Count > 0 ? $"; paid {string.Join(", ", paidAt)}" : "");
                free.Add((longest, line));
                run.Log($"FREE {longest,4} min: {line}");
            }
            catch (ApiException ex)
            {
                missing++;
                run.Log($"{pin.Id} '{pin.Name}': HTTP {(int)ex.StatusCode} {ApcoaFlowApiError.TryRead(ex)?.Code}");
            }
        }

        run.Log($"--- {matches.Count} checked: {free.Count} free now, {paid} paid (or spent by this account), " +
                $"{notStartable} can't be started, {auto} plate recognition, {missing} errors ---");
        foreach (var group in free.GroupBy(f => f.Minutes).OrderBy(g => g.Key))
            run.Log($"free {group.Key} min: {group.Count()}");
        foreach (var (_, line) in free.OrderBy(f => f.Minutes)) run.Log(line);
    }
}
