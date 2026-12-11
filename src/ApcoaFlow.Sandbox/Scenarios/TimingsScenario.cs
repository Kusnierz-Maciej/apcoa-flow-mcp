using System.Collections.Concurrent;
using System.Diagnostics;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Auth;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: how long every read call takes: the first login of the run (with DNS / connect / TLS timed apart from the
/// server), <c>SANDBOX_ROUNDS</c> (default 20) paced rounds over all read endpoints, the same call on a fresh connection
/// after 90 s idle, a burst of 10 parallel quotes, the duration presets, then 3 refresh and 3 password
/// grants. Prints n / p50 / p95 / max per call. Read-only; paced under the rate limit, so no queue time is measured.
/// The client's own limits (4.5 s an attempt, 10 s in all, retries) cut slow calls and hide the presets' time; for raw
/// times run it with <c>Resilience__TotalTimeout=00:01:00 Resilience__AttemptTimeout=00:01:00 Resilience__MaxRetries=0</c>.
/// WHY: choosing the client's timeouts and retries. Run it as the first sandbox run after some hours: the first login
/// after a long pause is the interesting one.
/// FOUND (2026-12-11, 12 days after the last sandbox run): first login 68.7 s, of which 0.37 s DNS + connect + TLS (the
/// server is slow, not the network); the logins right after it 7.3–8.2 s; refresh 0.12–0.24 s. Reads: p95 ≤ 0.84 s
/// except <c>spaces/{id}</c> with hours 1–23 (p50 1.9 s, max 3.5 s). 10 parallel quotes 0.93 s at most. A fresh
/// connection adds ~60 ms. The presets answered after 22.6 s. No errors in 243 exchanges. (Run before the client had time limits.)
/// </summary>
public sealed class TimingsScenario : IScenario
{
    public string Name => "timings";
    public string Description => "Latency of every read call, logins (cold / warm), idle connections and a burst: n, p50, p95, max. ~11 min, read-only.";

    private const string Parking = "f6d7d36f-1fda-4610-bab9-75d92ed62e77"; // Biedronka Opole, as in QuotesScenario
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(1100);

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        var tokens = services.GetRequiredService<TokenClient>();
        var credentials = services.GetRequiredService<ApcoaFlowCredentials>();
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("SANDBOX_ROUNDS"), out var n) && n is > 0 and <= 100 ? n : 20;
        var times = new ConcurrentDictionary<string, ConcurrentBag<(double Ms, string Result)>>();

        using var connections = new ActivityListener
        {
            ShouldListenTo = s => s.Name.StartsWith("Experimental.System.Net", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => run.Log($"     net: {a.OperationName} {a.DisplayName} {a.Duration.TotalMilliseconds:0} ms {a.Status}"),
        };
        ActivitySource.AddActivityListener(connections);

        async Task<T?> Timed<T>(string label, Func<Task<T>> call)
        {
            var sw = Stopwatch.StartNew();
            var result = "ok";
            try
            {
                var answer = await call();
                if (answer is TokenGrantOutcome grant) result = grant.Kind.ToString();
                return answer;
            }
            catch (ApiException ex) { result = $"HTTP {(int)ex.StatusCode}"; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { result = ex.GetType().Name; }
            finally { times.GetOrAdd(label, _ => []).Add((sw.Elapsed.TotalMilliseconds, result)); }
            return default;
        }

        var first = await Timed("password grant, first of the run", () => tokens.PasswordGrantAsync(credentials, ct));
        run.Log($"first login: {first.Kind} {first.Detail}");
        if (first.Kind != TokenGrantOutcomeKind.Ok)
            return;

        var vehicle = (await api.GetVehiclesAsync(ct)).First(); // logs in once more, through the token store
        var history = (await api.GetSessionsHistoryAsync(ct: ct)).FirstOrDefault();
        Task<PriceQuote> Quote() => api.GetPriceAsync(new PriceQuery
        {
            SpaceId = Parking, LicensePlateId = vehicle.Id, Duration = 3600, StartDate = UtcMillisecondsConverter.ToWire(DateTimeOffset.UtcNow),
        }, ct);

        var calls = new List<(string Label, Func<Task> Run)>
        {
            ("users/profile", () => Timed("users/profile", () => api.GetUserProfileAsync(ct))),
            ("vehicles", () => Timed("vehicles", () => api.GetVehiclesAsync(ct))),
            ("paymentMethods?spaceId", () => Timed("paymentMethods?spaceId", () => api.GetPaymentMethodsAsync(Parking, ct))),
            ("search", () => Timed("search", () => api.SearchAsync(new SearchQuery { Query = "Biedronka", Latitude = 50.67, Longitude = 17.92, IsParking = true }, ct))),
            ("getByBoundingBox", () => Timed("getByBoundingBox", () => api.GetSpacesByBoundingBoxAsync(
                new BoundingBoxQuery { NeLatitude = 50.75, NeLongitude = 18.05, SwLatitude = 50.60, SwLongitude = 17.80, Zoom = 14 }, ct))),
            ("spaces/{id}", () => Timed("spaces/{id}", () => api.GetSpaceAsync(Parking, ct: ct))),
            ("spaces/{id} 1-23 h", () => Timed("spaces/{id} 1-23 h", () => api.GetSpaceAsync(Parking, Enumerable.Range(1, 23), ct))),
            ("prices", () => Timed("prices", Quote)),
            ("sessions", () => Timed("sessions", () => api.GetSessionsAsync(ct))),
            ("sessionsHistory", () => Timed("sessionsHistory", () => api.GetSessionsHistoryAsync(ct: ct))),
        };
        if (history is not null)
            calls.Add(("sessionsHistory/{id}", () => Timed("sessionsHistory/{id}", () => api.GetSessionsHistoryDetailsAsync(history.Id, ct))));

        await Task.Delay(TimeSpan.FromSeconds(5), ct); // refill the burst
        for (var round = 0; round < rounds; round++)
            foreach (var (_, call) in calls)
            {
                await call();
                await Task.Delay(Pace, ct);
            }

        for (var i = 0; i < 2; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(90), ct); // past the 60 s idle limit of pooled connections
            await Timed("sessions, after 90 s idle", () => api.GetSessionsAsync(ct));
        }

        await Task.Delay(TimeSpan.FromSeconds(10), ct);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Timed("prices, 10 in parallel", Quote)));
        await Task.Delay(TimeSpan.FromSeconds(10), ct);

        await Timed("lengthOfStayPresets", () => api.GetLengthOfStayPresetsAsync(Parking, vehicle.Id, ct: ct));

        var refreshToken = first.Tokens!.RefreshToken!;
        for (var i = 0; i < 3; i++)
        {
            var refreshed = await Timed("refresh grant", () => tokens.RefreshGrantAsync(refreshToken, ct));
            refreshToken = refreshed.Tokens?.RefreshToken ?? refreshToken;
            await Timed("password grant, warm", () => tokens.PasswordGrantAsync(credentials, ct));
            await Task.Delay(Pace, ct);
        }

        run.Log($"{"call",-36}{"n",4}{"p50",8}{"p95",8}{"max",8}  results");
        foreach (var (label, samples) in times.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var ms = samples.Select(s => s.Ms).Order().ToArray();
            double At(double p) => ms[Math.Min(ms.Length - 1, (int)(ms.Length * p))];
            run.Log($"{label,-36}{ms.Length,4}{At(.5),8:0}{At(.95),8:0}{ms[^1],8:0}  " +
                    string.Join(", ", samples.GroupBy(s => s.Result).Select(g => $"{g.Key}×{g.Count()}")));
        }
    }
}
