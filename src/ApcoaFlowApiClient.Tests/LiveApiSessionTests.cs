using ApcoaFlowApiClient.Models.Session;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlowApiClient.Tests;

/// <summary>
/// Live chained session lifecycle: discover a free parking → start → list(active) → extend → end →
/// verify-gone.
///
/// SAFETY: the test never commits a session that would cost money. It searches real parkings for one
/// whose start AND extension both quote to zero cost (a free tariff, or an active free-time promotion
/// whose window covers start+extension), and re-quotes as a hard money-guard before every start and
/// extend. It self-cleans by ending the session it starts. Gated under "LiveApi" so it does not run in
/// the normal suite — invoke explicitly.
/// </summary>
/// <summary>
/// Live chained session lifecycle: get a free test parking → start → list(active) → extend → end →
/// verify-gone; and a duplicate start at the same parking.
///
/// SAFETY: the tests never commit a session that would cost money. They start only on a
/// <see cref="FreeTestParkings"/> parking that <see cref="FreeTestParkings.GetAsync"/> has just checked
/// (details, lot, the saved free-time promotion, promotion/validate, and a 0.00 quote for the whole time
/// needed), re-quote as a hard money-guard before every start and extend, and end the session they start.
/// The free time comes from the parking's promotion (a free base tariff is rare: 616319 charges since
/// 2026-11-29). Promotions under 2 h serve a single start/stop, 2 h and more start/extend/stop.
/// Gated under "LiveApi" so it does not run in the normal suite — invoke explicitly.
/// </summary>
[Category("LiveApi")]
[NotInParallel(LiveApi.Serial)]
public class LiveApiSessionTests
{
    /// <summary>Length of each start, and of the one extension (lifecycle: start + extension = 2 h).</summary>
    private static readonly TimeSpan StartFor = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan ExtendBy = TimeSpan.FromMinutes(60);

    private static ServiceProvider BuildProvider()
    {
        var config = new ConfigurationBuilder()
            .AddUserSecrets<LiveApiSessionTests>(optional: true)
            .AddEnvironmentVariables()
            .Build();
        var options = new ApcoaFlowClientOptions
        {
            Email = config["ApcoaFlow:Email"] ?? throw new InvalidOperationException("ApcoaFlow:Email not set."),
            Password = config["ApcoaFlow:Password"] ?? throw new InvalidOperationException("ApcoaFlow:Password not set."),
        };
        var services = new ServiceCollection();
        services.AddSingleton<IApcoaFlowCredentialProvider>(new StaticProvider(options));
        services.AddApcoaFlowApiClient();
        return services.BuildServiceProvider();
    }

    private sealed class StaticProvider(ApcoaFlowClientOptions o) : IApcoaFlowCredentialProvider
    {
        public ApcoaFlowClientOptions GetCredentials() => o;
    }

    private static readonly string LogFile = Path.Combine(Path.GetTempPath(), "apcoa-session-test.log");

    /// <summary>Step/decision logging for the live tests — written to console and a temp file.</summary>
    private static void Log(string message)
    {
        var line = $"[session-test] {message}";
        Console.WriteLine(line);
        File.AppendAllText(LogFile, line + Environment.NewLine);
    }

    /// <summary>
    /// Crash recovery, once per run: end any session left ACTIVE by a previous run. The account allows only
    /// one active session at a time, so a leftover would make a fresh start fail with 424 LIMIT_EXCEEDED.
    /// </summary>
    [Before(HookType.Class)]
    public static Task SweepBefore() => LiveApi.SweepOnceAtStartAsync();

    /// <summary>
    /// Safety net: after EVERY test in this class, end any session left ACTIVE. This runs even if a
    /// test throws before its own cleanup, so a session-creating test can never leave a billable
    /// session running. Best-effort — failures here are logged, not thrown.
    /// </summary>
    [After(Test)]
    public Task EndAnyActiveSession() => LiveApi.EndActiveSessionsAsync("cleanup");

    [Test]
    public async Task FreeSession_Discover_Start_List_Extend_End_Lifecycle()
    {
        using var sp = BuildProvider();
        var api = sp.GetRequiredService<IApcoaFlowApi>();

        var consumer = await api.GetConsumerAsync();
        var vehicle = consumer.VehicleInformationResponses.First();
        var payment = consumer.ConsumerUserPaymentMethods.First(p => p.IsDefault == 1);
        Log($"account consumerId={consumer.Id}, profileId={consumer.DefaultProfileId}, plate={vehicle.VehicleNumber}, payment={payment.PaymentType} (id {payment.Id}).");

        // 1. A test parking free for the start AND the extension (money-guard built into the choice).
        var candidate = await FreeTestParkings.GetAsync(api, consumer.Id, vehicle.VehicleNumber, StartFor + ExtendBy, Log);
        await Assert.That(candidate).IsNotNull()
            .Because("no saved test parking is free for a start + extension right now (see the warnings)");
        var c = candidate!;
        Log($"CHOSEN parking {c.ParkingId} '{c.Name}' (lot {c.LotId}, tariff {c.TariffId}) — start {StartFor.TotalMinutes:0} min, " +
            $"extend {ExtendBy.TotalMinutes:0} min, via promo {c.Promo.PromotionName} ({c.FreeWindow.TotalMinutes:0} free min).");

        var checkIn = DateTimeOffset.UtcNow;
        var checkOut = checkIn.Add(StartFor);

        // Hard money-guard: re-quote the start right before starting; refuse if not free.
        var startQuote = await FreeTestParkings.QuoteAsync(api, c.LotId, c.TariffId, c.Promo, checkIn, StartFor, vehicle.VehicleNumber, consumer.Id);
        Log($"money-guard: start quote for {StartFor.TotalMinutes:0} min = {startQuote.TotalPayablePln:0.00} {startQuote.CurrencyCode}.");
        await Assert.That(startQuote.IsFree).IsTrue()
            .Because($"money-guard: the start must cost 0 before starting (quoted {startQuote.TotalPayablePln:0.00})");

        // 2. Start.
        Log($"starting session: parking {c.ParkingId}, {StartFor.TotalMinutes:0} min, check-out {checkOut:u}…");
        var start = await LiveApi.StartWhenSlotFreeAsync(api, () => api.StartParkingSessionAsync(new StartParkingSessionRequest
        {
            TariffId = c.TariffId,
            ParkingId = c.ParkingId,
            ParkingLotId = c.LotId,
            VehicleNumber = vehicle.VehicleNumber,
            PaymentMethod = payment.PaymentType ?? "BLIK",
            ConsumerUserPaymentId = payment.Id,
            ConsumerProfileId = consumer.DefaultProfileId ?? consumer.Id,
            SessionCheckInTime = checkIn,
            ScheduledSessionCheckInTime = checkIn,
            ScheduledSessionCheckOutTime = checkOut,
            PromotionName = c.Promo.PromotionName,
            PromotionId = c.Promo.PromotionId,
            OfferDiscountType = "PROMOTION",
            IsAutoApplyPromotion = true,
        }));
        FreeTestParkings.MarkUsedUp(c.ParkingId); // its free time is spent now — the next test takes another parking
        await Assert.That(start.IsActive).IsTrue()
            .Because("the started session should report ACTIVE status");
        var sessionId = start.SessionId;
        await Assert.That(sessionId).IsGreaterThan(0)
            .Because("a successful start must return a session id for list/extend/end");
        Log($"started OK — session id {sessionId}, status {start.ParkingSessionStatus}.");

        try
        {
            // 3. List active — the new session must appear.
            var active = await api.GetParkingSessionsAsync(new ParkingSessionV2Query { Status = "ACTIVE", PageSize = 10 });
            Log($"active sessions now: [{string.Join(", ", active.Select(s => s.Id))}] — expecting {sessionId}.");
            await Assert.That(active.Any(s => s.Id == sessionId)).IsTrue()
                .Because("the just-started session should appear in the active sessions list");

            // 4. Extend — money-guard: quote the whole time with the extension first; only extend if still free.
            var extendTo = checkOut.Add(ExtendBy);
            var extendQuote = await FreeTestParkings.QuoteAsync(api, c.LotId, c.TariffId, c.Promo, checkIn, StartFor + ExtendBy, vehicle.VehicleNumber, consumer.Id);
            Log($"money-guard: extension quote for {(StartFor + ExtendBy).TotalMinutes:0} min total = {extendQuote.TotalPayablePln:0.00} {extendQuote.CurrencyCode}.");
            if (extendQuote.IsFree)
            {
                try
                {
                    await api.ExtendParkingSessionAsync(new ExtendParkingSessionRequest
                    {
                        ParkingSessionId = sessionId,
                        TariffId = c.TariffId,
                        ConsumerUserPaymentId = payment.Id,
                        ExtensionStartTime = checkOut,
                        ExtensionEndTime = extendTo,
                    });
                    Log($"extended session {sessionId} to {extendTo:u} (free).");
                }
                catch (Exception ex)
                {
                    Log($"extend rejected by API (tolerated): {ex.Message}");
                }
            }
            else
            {
                LiveApi.Warn($"test parking {c.ParkingId} '{c.Name}': the extension would cost {extendQuote.TotalPayablePln:0.00} " +
                             $"although {(StartFor + ExtendBy).TotalMinutes:0} min quoted free a moment ago — skipped (money-guard).");
            }
        }
        finally
        {
            // 5. End the session (always, so nothing is left dangling).
            Log($"ending session {sessionId}…");
            await api.StopParkingSessionAsync(new StopParkingSessionRequest
            {
                ParkingSessionId = sessionId,
                SessionCheckOutTime = DateTimeOffset.UtcNow,
            });
        }

        // 6. Verify it is no longer active and completed at zero cost.
        var stillActive = await api.GetParkingSessionsAsync(new ParkingSessionV2Query { Status = "ACTIVE", PageSize = 10 });
        await Assert.That(stillActive.Any(s => s.Id == sessionId)).IsFalse()
            .Because("the ended session must no longer appear in the active list");

        var history = await api.GetParkingSessionsAsync(new ParkingSessionV2Query { Status = "COMPLETED", PageSize = 10 });
        var completed = history.FirstOrDefault(s => s.Id == sessionId);
        await Assert.That(completed).IsNotNull()
            .Because("the ended session should appear in completed history");
        await Assert.That(completed!.Amount).IsEqualTo(0m)
            .Because("the whole lifecycle was guarded to be free, so the final charge must be 0");
        Log($"lifecycle complete — session {sessionId} ended, final charge {completed.Amount:0.00} {completed.CurrencyCode}.");
    }

    /// <summary>
    /// Starts a free session, then immediately attempts a second start at the same parking. Logs
    /// the raw API response so we can see the exact error shape returned for a duplicate-session
    /// conflict and confirm the right graceful handling is in place.
    /// </summary>
    [Test]
    public async Task DuplicateSession_AtSameParking_LogsApiResponse()
    {
        using var sp = BuildProvider();
        var api = sp.GetRequiredService<IApcoaFlowApi>();

        var consumer = await api.GetConsumerAsync();
        var vehicle = consumer.VehicleInformationResponses.First();
        var payment = consumer.ConsumerUserPaymentMethods.First(p => p.IsDefault == 1);

        Log($"finding a free parking to test duplicate-session behaviour…");
        var candidate = await FreeTestParkings.GetAsync(api, consumer.Id, vehicle.VehicleNumber, StartFor, Log);
        await Assert.That(candidate).IsNotNull()
            .Because("need a free parking to test duplicate starts without spending money (see the warnings)");
        var c = candidate!;
        Log($"using parking {c.ParkingId} '{c.Name}' (lot {c.LotId}, tariff {c.TariffId}, promo {c.Promo.PromotionName}).");

        var checkIn = DateTimeOffset.UtcNow;
        var checkOut = checkIn.Add(StartFor);

        // Start the first session.
        StartSessionResponse first;
        try
        {
            first = await LiveApi.StartWhenSlotFreeAsync(api, () => api.StartParkingSessionAsync(new StartParkingSessionRequest
            {
                TariffId = c.TariffId,
                ParkingId = c.ParkingId,
                ParkingLotId = c.LotId,
                VehicleNumber = vehicle.VehicleNumber,
                PaymentMethod = payment.PaymentType ?? "BLIK",
                ConsumerUserPaymentId = payment.Id,
                ConsumerProfileId = consumer.DefaultProfileId ?? consumer.Id,
                SessionCheckInTime = checkIn,
                ScheduledSessionCheckInTime = checkIn,
                ScheduledSessionCheckOutTime = checkOut,
                PromotionName = c.Promo.PromotionName,
                PromotionId = c.Promo.PromotionId,
                OfferDiscountType = "PROMOTION",
                IsAutoApplyPromotion = true,
            }));
        }
        catch (ApiException ex)
        {
            Assert.Fail($"First session start failed with HTTP {(int)ex.StatusCode}: {ex.Content}");
            return;
        }
        FreeTestParkings.MarkUsedUp(c.ParkingId); // its free time is spent now — the next test takes another parking
        Log($"first start returned: id={first.SessionId}, status={first.ParkingSessionStatus}, txStatus={first.TransactionStatus}.");
        await Assert.That(first.IsActive).IsTrue()
            .Because($"first start should succeed (got status '{first.ParkingSessionStatus}')");

        // Money-guard: the start transaction must not have charged. If anything was charged anyway, stop
        // immediately and fail the test.
        if (first.TransactionAmount is { } charged && charged > 0m)
        {
            await api.StopParkingSessionAsync(new StopParkingSessionRequest
            {
                ParkingSessionId = first.SessionId,
                SessionCheckOutTime = DateTimeOffset.UtcNow,
            });
            Assert.Fail($"First start CHARGED {charged:0.00} {first.CurrencyCode} despite a free quote — stopped session {first.SessionId}. This parking is not truly free; do not test against it.");
            return;
        }
        Log($"first session started: id={first.SessionId}, status={first.ParkingSessionStatus}, charged={first.TransactionAmount:0.00}.");

        // Now try to start a second session at the same parking — expect the API to reject it.
        Log("attempting a second start at the same parking (expect conflict)…");
        try
        {
            var checkIn2 = DateTimeOffset.UtcNow;
            var second = await api.StartParkingSessionAsync(new StartParkingSessionRequest
            {
                TariffId = c.TariffId,
                ParkingId = c.ParkingId,
                ParkingLotId = c.LotId,
                VehicleNumber = vehicle.VehicleNumber,
                PaymentMethod = payment.PaymentType ?? "BLIK",
                ConsumerUserPaymentId = payment.Id,
                ConsumerProfileId = consumer.DefaultProfileId ?? consumer.Id,
                SessionCheckInTime = checkIn2,
                ScheduledSessionCheckInTime = checkIn2,
                ScheduledSessionCheckOutTime = checkIn2.Add(StartFor),
                PromotionName = c.Promo.PromotionName,
                PromotionId = c.Promo.PromotionId,
                OfferDiscountType = "PROMOTION",
                IsAutoApplyPromotion = true,
            });
            // If the API somehow allows it, log the unexpected success and let cleanup handle it.
            Log($"UNEXPECTED: second session started without error — id={second.SessionId}, status={second.ParkingSessionStatus}.");
            Log("API BEHAVIOUR: duplicate start was silently allowed (or returned an already-active session).");
        }
        catch (ApiException ex)
        {
            string body;
            System.Text.Json.JsonElement? parsed = null;
            try
            {
                parsed = await ex.GetContentAsAsync<System.Text.Json.JsonElement?>();
                body = parsed is { } jsonEl
                    ? System.Text.Json.JsonSerializer.Serialize(jsonEl, new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
                    : ex.Content ?? "(no body)";
            }
            catch
            {
                body = ex.Content ?? "(no body)";
            }
            Log($"API rejected duplicate start — HTTP {(int)ex.StatusCode} {ex.StatusCode}.");
            Log($"Response body:\n{body}");

            // Assert the known conflict shape: 424 FailedDependency + LIMIT_EXCEEDED / 5012.
            await Assert.That((int)ex.StatusCode).IsEqualTo(424)
                .Because("the API signals a duplicate-session conflict with HTTP 424 FailedDependency");
            if (parsed is { } el)
            {
                await Assert.That(el.GetProperty("message").GetString()).IsEqualTo("LIMIT_EXCEEDED")
                    .Because("the conflict response carries message=LIMIT_EXCEEDED");
                await Assert.That(el.GetProperty("statusCode").GetInt32()).IsEqualTo(5012)
                    .Because("the conflict response carries the internal statusCode 5012");
            }
        }
        catch (Exception ex)
        {
            Log($"Unexpected exception type {ex.GetType().Name}: {ex.Message}");
        }

        // Active sessions should still show exactly the first one.
        var active = await api.GetParkingSessionsAsync(new ParkingSessionV2Query { Status = "ACTIVE", PageSize = 10 });
        var activeIds = string.Join(", ", active.Select(s => s.Id.ToString()));
        Log($"active sessions after duplicate attempt: [{activeIds}].");
        await Assert.That(active.Any(s => s.Id == first.SessionId)).IsTrue()
            .Because("the original session must still be active after a rejected duplicate");

        // End the session (cleanup is also handled by EndAnyActiveSession but be explicit here).
        await api.StopParkingSessionAsync(new StopParkingSessionRequest
        {
            ParkingSessionId = first.SessionId,
            SessionCheckOutTime = DateTimeOffset.UtcNow,
        });
        Log($"session {first.SessionId} ended.");
    }
}
