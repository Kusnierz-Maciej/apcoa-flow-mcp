using System.Net;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Models;
using Refit;

namespace ApcoaFlowApiClient.Tests.Live;

/// <summary>
/// The session contract, in ONE free cycle per run (a shop's free time is once per 4 h per parking, so each start
/// counts): start → listed as running → a second start for the plate is refused → free extend → stop (204) → a second
/// stop is 204 too → extending a stopped session is refused → history has it, 0.00. Starts only on a
/// <see cref="FreeTestParkings"/> parking whose dated quote for the vehicle is 0.00 for the whole cycle right before the
/// start; none free fails the test (with a warning): update the saved list.
/// </summary>
[Category("LiveApi")]
[NotInParallel(LiveApi.Serial)]
public class SessionContractTests
{
    private const int Minutes = 15;

    [Before(HookType.Class)]
    public static Task SweepAtStart() => LiveApi.SweepOnceAtStartAsync();

    [After(HookType.Test)]
    public Task EndAfterEachTest() => LiveApi.EndActiveSessionsAsync("after a SessionContractTests test");

    [After(HookType.Class)]
    public static Task Sweep() => LiveApi.EndActiveSessionsAsync("after SessionContractTests");

    [Test]
    public async Task Price_rows_are_the_default_cars_prices_and_free_time_is_per_car()
    {
        // find_parkings / get_parking_details read the default car's free time off the price rows without a quote
        // (2026-11-29). Pinned here: after a free session on the SECOND car, its quote is paid, while the rows (no plate)
        // and the default car's quote stay 0.00. One free start, on a saved parking free for both cars.
        var api = LiveApi.Api;
        var vehicles = await api.GetVehiclesAsync();
        var byDefault = LiveApi.DefaultCar(vehicles);
        var second = LiveApi.SecondCar(vehicles);

        FreeTestParkings.Chosen? parking = null;
        for (var tries = 0; tries < 8 && parking is null; tries++)
        {
            var candidate = await FreeTestParkings.GetAsync(api, second, freeFor: 60);
            if ((await LiveApi.QuoteAsync(api, candidate.Id, byDefault.Id, 60)).IsZero) parking = candidate;
            else FreeTestParkings.MarkUsedUp(candidate.Id); // spent for the default car: try another
        }
        if (parking is null)
            Assert.Fail("No saved free test parking is free for both cars right now; refresh FreeTestParkings.");

        var card = (await api.GetPaymentMethodsAsync(parking!.Id)).Single(m => m.IsDefault);
        var start = DateTimeOffset.UtcNow;
        var started = await api.StartParkingAsync(new StartParkingRequest
        {
            SpaceId = parking.Id, LicensePlateId = second.Id, PaymentMethodId = card.Id,
            StartDate = start, EndDate = start.AddMinutes(15),
        }, Guid.NewGuid().ToString());
        FreeTestParkings.MarkUsedUp(parking.Id);
        await api.StopParkingAsync(started.Id!);

        // Quotes right after a session can lag for a minute.
        var secondQuote = await LiveApi.QuoteAsync(api, parking.Id, second.Id, 60);
        for (var attempt = 0; attempt < 12 && secondQuote.IsZero; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            secondQuote = await LiveApi.QuoteAsync(api, parking.Id, second.Id, 60);
        }
        var hourRow = (await api.GetSpaceAsync(parking.Id, [1])).Prices.SelectMany(s => s.Prices)
            .Select(i => Money.TryParse(i.Price, out var m) ? m : (Money?)null).First(m => m is not null)!.Value;

        await Assert.That(secondQuote.IsZero).IsFalse().Because($"{second.LicensePlate} used its free time at {parking.Name}");
        await Assert.That((await LiveApi.QuoteAsync(api, parking.Id, byDefault.Id, 60)).IsZero).IsTrue()
            .Because($"free time is per car: the default car {byDefault.LicensePlate} hasn't used it");
        await Assert.That(hourRow.IsZero).IsTrue().Because("the price rows are the default car's prices, not the last car's");
    }

    [Test]
    public async Task Free_session_lifecycle()
    {
        var api = LiveApi.Api;
        var vehicle = LiveApi.FirstRegisteredCar(await api.GetVehiclesAsync());
        var parking = await FreeTestParkings.GetAsync(api, vehicle, 2 * Minutes); // covers the extend too
        var spaceId = parking.Id;

        var card = (await api.GetPaymentMethodsAsync(spaceId)).Single(m => m.IsDefault);
        var start = DateTimeOffset.UtcNow;
        var request = new StartParkingRequest
        {
            SpaceId = spaceId, LicensePlateId = vehicle.Id, PaymentMethodId = card.Id,
            StartDate = start, EndDate = start.AddMinutes(Minutes),
        };

        // Start: running at once, nothing pending.
        var started = await api.StartParkingAsync(request, Guid.NewGuid().ToString());
        FreeTestParkings.MarkUsedUp(spaceId); // its free time is spent now: later tests in this run skip it
        await Assert.That(started.Id).IsNotNull();
        await Assert.That(started.NeedsPaymentAction).IsFalse().Because("a free start with a saved card needs no payment step");

        var running = (await api.GetSessionsAsync()).SingleOrDefault(s => s.Id == started.Id);
        await Assert.That(running).IsNotNull().Because("a started session is listed by GET sessions right away");
        await Assert.That(running!.Status).IsEqualTo("active");
        await Assert.That(running.Vehicle!.LicensePlate).IsEqualTo(vehicle.LicensePlate);
        await Assert.That(running.Space!.Id).IsEqualTo(spaceId);

        // A second start for the same plate: 400 ParkingSessionInvalidArgument.
        var duplicate = await Assert.That(async () => await api.StartParkingAsync(request, Guid.NewGuid().ToString())).Throws<ApiException>();
        await Assert.That(duplicate!.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(ApcoaFlowApiError.TryRead(duplicate)?.Code).IsEqualTo(ApcoaFlowApiError.Codes.ParkingSessionInvalidArgument);

        // Free extend: the quote's endDate, then the same session runs longer.
        var extension = await api.GetUpdatedPriceAsync(started.Id!, Minutes * 60);
        if (extension.Total.IsZero)
        {
            await Assert.That(extension.EndDate).IsNotNull().Because("updatedPrice returns the new end");
            var answer = await api.UpdateParkingDurationAsync(new UpdateParkingDurationRequest
            {
                SessionId = started.Id!, NewEnd = extension.EndDate!.Value, PaymentMethodId = card.Id,
            });
            await Assert.That(answer.IsSuccessStatusCode).IsTrue();
            await Assert.That(answer.Content?.FailureReason).IsNull();
            var extended = (await api.GetSessionsAsync()).Single(s => s.Id == started.Id);
            await Assert.That(extended.EndDate!.Value).IsGreaterThan(running.EndDate!.Value).Because("the same session continues with the new end");
        }

        // Stop: 204; stopping again is 204 as well (silent success).
        await api.StopParkingAsync(started.Id!);
        await Assert.That((await api.GetSessionsAsync()).Any(s => s.Id == started.Id)).IsFalse();
        await api.StopParkingAsync(started.Id!);

        // Extending a stopped session: 400 ParkingSessionInvalidArgument.
        var lateExtend = await api.UpdateParkingDurationAsync(new UpdateParkingDurationRequest
        {
            SessionId = started.Id!, NewEnd = DateTimeOffset.UtcNow.AddMinutes(Minutes), PaymentMethodId = card.Id,
        });
        await Assert.That(lateExtend.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(ApcoaFlowApiError.TryRead((ApiException)lateExtend.Error!)?.Code).IsEqualTo(ApcoaFlowApiError.Codes.ParkingSessionInvalidArgument);

        // History: the session, billed at 0.00 (may take a moment to settle).
        SessionsHistoryDetails? details = null;
        for (var attempt = 0; attempt < 5 && details is not { IsSessionActive: false }; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(2));
            details = await api.GetSessionsHistoryDetailsAsync(started.Id!);
        }
        await Assert.That(details!.IsSessionActive).IsFalse();
        await Assert.That(Money.Parse(details.TotalPrice).IsZero).IsTrue().Because("the session was quoted free");
    }
}
