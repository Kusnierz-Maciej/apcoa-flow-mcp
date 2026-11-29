using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using ApcoaFlow.Sandbox.Dumping;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: one real post-pay session (WRITES, may cost money) at <c>SANDBOX_PARKING_ID</c> for the account's first car with
/// its default saved card: a dated quote for <c>SANDBOX_PLAN_MINUTES</c> (default 30, at most 60), the start with that
/// planned end, then every minute the running session (end, details, flags; the dump keeps the whole body, e.g.
/// <c>paymentAuthorizedAmount</c>), its history entry (404 while running?) and one <c>updatedPrice</c> for +15 min.
/// It stops the session at <c>SANDBOX_STOP_AFTER_MINUTES</c> if set; otherwise it waits for the planned end to see
/// whether the session ends by itself, and stops it 3 min after the planned end if it's still running. Then it reads
/// the bill from the history until it's settled (up to 10 min). Any error after the start stops the session.
/// Refuses unless <c>SANDBOX_ALLOW_PAID=yes</c>, when a session already runs, at a parking that can't be started from the
/// app's start button, or when the quote isn't post-pay (<c>prepaymentMode: none</c>).
/// WHY: Parafia Gdańsk ul. Wawelska 21 quotes 0.00 for every stay while its rules say "15 min free, then 3 PLN per
/// started hour" (user, 2026-11-29: "very fishy, try it"); and whether a post-pay session ends at its planned end and
/// is billed by its real length. Each run only with the user's OK and the cost told first.
/// FOUND (2026-11-29, Wawelska, 30 min, DEF56789, Sunday 19:51 local): started at once ({id}, no pending, no
/// clientSecret); running: postPay, extensionType flexible, can stop and extend, details "Total 0 PLN", history 404
/// throughout, updatedPrice +15 min 0.00. It **ended by itself** at the planned end (gone between 19:20:45 and
/// 19:21:46 UTC, planned 19:21:27) and history said billed, PLN 0.00 (Cost 0.00, convenience fee 0.00), paid, at
/// once. So Wawelska's 0.00 quote is its real price; its rules text is out of date.
/// </summary>
public sealed class PostPaySessionScenario : IScenario
{
    public string Name => "postpay-session";
    public string Description => "WRITES, may cost money: one post-pay session at SANDBOX_PARKING_ID (needs SANDBOX_ALLOW_PAID=yes), watched until billed.";

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        var id = Environment.GetEnvironmentVariable("SANDBOX_PARKING_ID");
        if (string.IsNullOrWhiteSpace(id) || Environment.GetEnvironmentVariable("SANDBOX_ALLOW_PAID") != "yes")
        {
            run.Log("Refused: set SANDBOX_PARKING_ID and SANDBOX_ALLOW_PAID=yes (only with the user's OK for this run).");
            return;
        }
        var plan = Math.Clamp(int.TryParse(Environment.GetEnvironmentVariable("SANDBOX_PLAN_MINUTES"), out var p) ? p : 30, 1, 60);
        int? stopAfter = int.TryParse(Environment.GetEnvironmentVariable("SANDBOX_STOP_AFTER_MINUTES"), out var s) ? Math.Clamp(s, 0, plan) : null;
        var api = services.GetRequiredService<IApcoaFlowApi>();

        var running = await api.GetSessionsAsync(ct);
        if (running.Count > 0)
        {
            run.Log($"Refused: {running.Count} session(s) already running ({string.Join(", ", running.Select(r => r.Id))}).");
            return;
        }
        var vehicle = (await api.GetVehiclesAsync(ct)).First();
        var details = await api.GetSpaceAsync(id, ct: ct);
        run.Log($"'{details.Name}' code {details.TariffCode}, cta {details.CtaButtonType}, auto-start {details.SessionsStartAutomatically}, max {details.MaxDuration}");
        if (details.CtaButtonType != "startParking" || details.SessionsStartAutomatically)
        {
            run.Log("Refused: not a parking you start from the app's start button.");
            return;
        }
        var card = (await api.GetPaymentMethodsAsync(id, ct)).FirstOrDefault(m => m.IsDefault && m.Flow == "saved");
        if (card is null)
        {
            run.Log("Refused: no default saved card.");
            return;
        }

        var start = DateTimeOffset.UtcNow;
        start = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero);
        var end = start.AddMinutes(plan);
        var quote = await api.GetPriceAsync(new PriceQuery
        {
            SpaceId = id, LicensePlateId = vehicle.Id, Duration = plan * 60, StartDate = UtcMillisecondsConverter.ToWire(start),
        }, ct);
        run.Log($"quote {plan} min for {vehicle.LicensePlate}: {quote.TotalPrice} (prepaymentMode {quote.PrepaymentMode}, requiresPrepayment {quote.RequiresPrepayment})");
        if (quote.PrepaymentMode != "none")
        {
            run.Log("Refused: the quote isn't post-pay; this probe is for post-pay parkings only.");
            return;
        }

        var answer = await api.StartParkingAsync(new StartParkingRequest
        {
            SpaceId = id, LicensePlateId = vehicle.Id, PaymentMethodId = card.Id, StartDate = start, EndDate = end,
        }, Guid.NewGuid().ToString(), ct);
        run.Log($"start answered id {answer.Id}, pendingId {answer.PendingId}, clientSecret {(string.IsNullOrEmpty(answer.ClientSecret) ? "none" : "SET")}");
        var sessionId = answer.Id;
        try
        {
            if (answer.IsPending)
                for (var i = 0; i < 15 && sessionId is null; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    var pending = await api.GetPendingStartAsync(answer.PendingId!, ct);
                    run.Log($"pending: {pending.Status} {pending.SessionId} {pending.FailureReason}");
                    if (pending.IsCompleted) sessionId = pending.SessionId;
                    if (pending.IsFailed) break;
                }
            sessionId ??= (await api.GetSessionsAsync(ct)).FirstOrDefault(x => x.Space?.Id == id)?.Id;
            if (sessionId is null)
            {
                run.Log("No running session found after the start; check get_active_sessions by hand.");
                return;
            }
            run.Log($"session {sessionId} planned {start:HH:mm}–{end:HH:mm} UTC");

            try
            {
                var more = await api.GetUpdatedPriceAsync(sessionId, 15 * 60, ct);
                run.Log($"updatedPrice +15 min: {more.TotalPrice} (endDate {more.EndDate:u})");
            }
            catch (ApiException ex) { run.Log($"updatedPrice: HTTP {(int)ex.StatusCode} {ApcoaFlowApiError.TryRead(ex)?.Code}"); }

            var stopAt = stopAfter is { } m ? start.AddMinutes(m) : end.AddMinutes(3);
            // Progress for the user following along: what's happening and how long until the test's latest end.
            string Left(DateTimeOffset at)
            {
                var l = at - DateTimeOffset.UtcNow;
                return l <= TimeSpan.Zero ? "0 min" : $"{(int)l.TotalMinutes} min {l.Seconds:00} s";
            }
            run.Log($"PROGRESS started: the session runs until its planned end {end:HH:mm} UTC; the test ends by {stopAt:HH:mm} UTC + up to 10 min for the bill");
            var stopped = false;
            while (true)
            {
                var now = DateTimeOffset.UtcNow;
                run.Log($"PROGRESS checking the session ({Left(end)} to its planned end, {Left(stopAt)} to the latest stop)");
                var mine = (await api.GetSessionsAsync(ct)).FirstOrDefault(x => x.Id == sessionId);
                if (mine is null)
                {
                    run.Log($"{now:HH:mm:ss} session no longer running ({(now >= end ? "after" : "BEFORE")} its planned end {end:HH:mm:ss})");
                    break;
                }
                run.Log($"{now:HH:mm:ss} running: end {mine.EndDate:u}, flow {mine.PaymentFlow}, extension {mine.ExtensionType}, " +
                        $"canStop {mine.SessionCanBeStopped}, canExtend {mine.SessionCanBeExtended}, details " +
                        string.Join("; ", mine.Details.Select(d => $"{d.Title} {d.SubTitle} {d.Footer}")));
                await HistoryAsync(api, run, sessionId, ct);
                if (now >= stopAt)
                {
                    run.Log("PROGRESS stopping the session");
                    run.Log($"{now:HH:mm:ss} stopping ({(stopAfter is null ? "still running 3 min after its planned end" : $"stop after {stopAfter} min")})");
                    await api.StopParkingAsync(sessionId, ct);
                    stopped = true;
                    break;
                }
                run.Log("PROGRESS waiting 60 s");
                await Task.Delay(TimeSpan.FromSeconds(60), ct);
            }
            run.Log(stopped ? "stopped by this probe" : "ended by itself");
            run.Log($"PROGRESS session over ({(stopped ? "stopped by the probe" : "it ended by itself")}); reading the bill, up to 10 min");

            for (var i = 0; i < 20; i++)
            {
                run.Log($"PROGRESS checking the bill (attempt {i + 1}/20)");
                var h = await HistoryAsync(api, run, sessionId, ct);
                if (h is { State: "billed" } && Money.TryParse(h.TotalPrice, out _)) break;
                run.Log("PROGRESS bill not settled yet, waiting 30 s");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            var listed = (await api.GetSessionsHistoryAsync(1, 8, ct)).FirstOrDefault(x => x.Id == sessionId);
            run.Log($"history list: {listed?.TotalPrice} {listed?.PaymentStatus} {listed?.State} end {listed?.EndDate:u}");
            run.Log($"PROGRESS done: billed {listed?.TotalPrice ?? "unknown"}");
            sessionId = null; // done: nothing to clean up
        }
        finally
        {
            if (sessionId is not null)
            {
                run.Log($"cleanup: stopping {sessionId}");
                try { await api.StopParkingAsync(sessionId, CancellationToken.None); }
                catch (Exception ex) { run.Log($"cleanup stop failed: {ex.Message} — END IT BY HAND"); }
            }
        }
    }

    private static async Task<SessionsHistoryDetails?> HistoryAsync(IApcoaFlowApi api, DumpRun run, string sessionId, CancellationToken ct)
    {
        try
        {
            var h = await api.GetSessionsHistoryDetailsAsync(sessionId, ct);
            run.Log($"   history: {h.State}, active {h.IsSessionActive}, {h.StartDate:u}–{h.EndDate:u}, total {h.TotalPrice}, " +
                    string.Join("; ", h.PriceItems.Select(x => $"{x.Label} {x.Price}")));
            return h;
        }
        catch (ApiException ex)
        {
            run.Log($"   history: HTTP {(int)ex.StatusCode} {ApcoaFlowApiError.TryRead(ex)?.Code}");
            return null;
        }
    }
}
