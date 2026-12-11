using System.Net;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Refit;
using static ApcoaFlowMcp.Tests.FakeApi;

namespace ApcoaFlowMcp.Tests;

public class WriteToolTests
{
    private static Task NoStart(IApcoaFlowApi api) =>
        api.DidNotReceive().StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

    [Test]
    public async Task Free_start_uses_the_default_card_the_minute_and_the_whole_free_window()
    {
        var api = ForStarts(minutes => minutes <= 90 ? 0m : 2m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ReadToolTests.Curve(ParkingId, ParkingName, [0m, 2m, 6m], hint: 90));

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "abc 12345");

        await Assert.That(text).StartsWith("Started:");
        await Assert.That(text).Contains("(free)");
        await api.Received(1).StartParkingAsync(Arg.Is<StartParkingRequest>(r =>
                r!.SpaceId == ParkingId && r.LicensePlateId == VehicleId && r.PaymentMethodId == CardId &&
                r.StartDate == Now && r.EndDate == Now.AddMinutes(90)),
            Arg.Is<string>(k => k!.Length == 36), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task A_parking_the_tools_cant_start_is_refused_and_nothing_starts()
    {
        // Only ctaButtonType "startParking" is started; any other kind (a charger, a pay-on-exit car park — not
        // supported, docs/PAY-ON-EXIT-FINDINGS.md) is refused with no start call.
        var api = ForStarts(_ => 0m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>()).Returns(new SpaceDetails
        {
            Id = ParkingId, Name = ParkingName, CtaButtonType = "somethingNew",
        });

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345");

        await Assert.That(text).Contains($"Sessions can't be started at {ParkingName} with these tools. Nothing was started.");
        await NoStart(api);
    }

    [Test]
    public async Task A_plate_recognition_parking_that_cant_be_started_says_so()
    {
        var api = ForStarts(_ => 0m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>()).Returns(new SpaceDetails
        {
            Id = ParkingId, Name = "Lidl Poznań ul. Fabryczna 23", CtaButtonType = "none", SessionsStartAutomatically = true,
        });

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, "Lidl Poznań ul. Fabryczna 23", "ABC12345");

        await Assert.That(text).Contains("recognises plates and starts and ends sessions by itself");
        await NoStart(api);
    }

    [Test]
    public async Task A_started_session_without_an_end_time_reminds_the_user_to_end_it()
    {
        var api = ForStarts(_ => 0m);
        var noEnd = FakeApi.StartedSession();
        noEnd.EndDate = null;
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([], [noEnd]);

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).StartsWith("Started:");
        await Assert.That(text).EndsWith("Note: it has no end time and runs until it's ended: remember to end it (end_session) when you leave.");
    }

    [Test]
    public async Task Paid_start_first_returns_the_price_and_starts_nothing()
    {
        var api = ForStarts(minutes => minutes <= 60 ? 5m : 7m, prepaymentMode: "none");

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60);

        await Assert.That(text).Contains("1 h at Targowiska Miejskie Ostrów Wlkp. III for ABC12345 costs 5.00 PLN, charged at the end to visa ****1234.");
        await Assert.That(text).Contains("durationMinutes=60 and confirmedCost=5.00");
        await NoStart(api);
    }

    [Test]
    public async Task A_paid_quote_suggests_the_longest_stay_at_the_same_price_from_the_tariff_table()
    {
        // The table: up to 1 h 0.40, up to 2 h 0.80, day 5.00 (Przy Ratuszu-like: 0.40 per started hour).
        var api = ForStarts(minutes => minutes <= 60 ? 0.40m : minutes <= 120 ? 0.80m : 5m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>()).Returns(ReadToolTests.Curve(ParkingId, ParkingName, [0.40m, 0.80m, 1.20m]));

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 15);

        await Assert.That(text).Contains("The same 0.40 PLN covers up to 1 h, so the session will run until about 16:00");
        await Assert.That(text).Contains("call again with durationMinutes=15 and confirmedCost=0.40");
        await NoStart(api);
    }

    [Test]
    public async Task A_confirmed_paid_start_runs_to_the_longest_stay_at_the_same_price()
    {
        var api = ForStarts(minutes => minutes <= 60 ? 0.40m : minutes <= 120 ? 0.80m : 5m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>()).Returns(ReadToolTests.Curve(ParkingId, ParkingName, [0.40m, 0.80m, 1.20m]));

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 15, confirmedCost: 0.40m);

        await Assert.That(text).StartsWith("Started:");
        await Assert.That(text).Contains("It runs until 16:00: 1 h cost the same as the 15 min asked for.");
        await api.Received(1).StartParkingAsync(Arg.Is<StartParkingRequest>(r => r != null && r.EndDate - r.StartDate == TimeSpan.FromHours(1)),
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task A_free_start_runs_to_the_end_of_the_free_window()
    {
        // A shop's free 1 h 30 min: 30 minutes asked, the whole free time taken.
        var api = ForStarts(minutes => minutes <= 90 ? 0m : 2m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ReadToolTests.Curve(ParkingId, ParkingName, [0m, 2m, 6m], hint: 90));

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).Contains("It runs until 16:30: 1 h 30 min cost the same as the 30 min asked for.");
        await api.Received(1).StartParkingAsync(Arg.Is<StartParkingRequest>(r => r != null && r.EndDate - r.StartDate == TimeSpan.FromMinutes(90)),
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task An_extension_runs_to_the_longest_stay_the_tariff_prices_the_same()
    {
        // Chorzów-like: 3 PLN the first hour, +4 PLN per started hour, 30 PLN cap from 8 h. A session at 8 h extended by
        // 1 h costs nothing more; the curve is flat to its last mark (23 h), and a day cap counts 24 h from the start
        // (2026-11-30), so a full day is checked first — one quote, and it costs the same.
        var api = ForStarts(_ => 0m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ReadToolTests.Curve(ParkingId, ParkingName, [3m, 7m, 11m, 15m, 19m, 23m, 27m, 30m]));
        var end = Now.AddHours(8);
        Session S(DateTimeOffset until) => new() { Id = "s1", StartDate = Now, EndDate = until, SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName }, Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([S(end)], [S(Now.AddHours(24))]);
        api.GetUpdatedPriceAsync("s1", 3600, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = end.AddHours(1) });
        api.GetUpdatedPriceAsync("s1", 16 * 3600, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = Now.AddHours(24) });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 60);

        await Assert.That(text).StartsWith("Extended:");
        await Assert.That(text).Contains("it cost the same");
        await api.Received(1).UpdateParkingDurationAsync(Arg.Is<UpdateParkingDurationRequest>(r => r != null && r.NewEnd == Now.AddHours(24)), Arg.Any<CancellationToken>());
        await api.DidNotReceive().GetUpdatedPriceAsync("s1", 15 * 3600, Arg.Any<CancellationToken>()); // 23 h wasn't needed
        await api.DidNotReceive().GetUpdatedPriceAsync("s1", 2 * 3600, Arg.Any<CancellationToken>()); // nor the full-hour fallback
    }

    [Test]
    public async Task An_extension_runs_to_23_h_when_the_curve_is_flat_to_its_end_but_a_full_day_costs_more()
    {
        // A daytime street zone: today's charge stays flat to 23 h, but the next morning's paid hour falls before 24 h.
        var api = ForStarts(_ => 0m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ReadToolTests.Curve(ParkingId, ParkingName, [3m, 7m, 11m, 15m, 19m, 23m, 27m, 30m]));
        var end = Now.AddHours(8);
        Session S(DateTimeOffset until) => new() { Id = "s1", StartDate = Now, EndDate = until, SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName }, Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([S(end)], [S(Now.AddHours(23))]);
        api.GetUpdatedPriceAsync("s1", 3600, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = end.AddHours(1) });
        api.GetUpdatedPriceAsync("s1", 16 * 3600, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 1.00", EndDate = Now.AddHours(24) });
        api.GetUpdatedPriceAsync("s1", 15 * 3600, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = Now.AddHours(23) });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 60);

        await Assert.That(text).Contains("it cost the same");
        await api.Received(1).UpdateParkingDurationAsync(Arg.Is<UpdateParkingDurationRequest>(r => r != null && r.NewEnd == Now.AddHours(23)), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task An_extension_runs_to_the_next_full_hour_when_that_costs_the_same()
    {
        // Session from 14:00 UTC to 14:30; +15 min (to 14:45) costs 0.40 and so does +30 min (to the full hour 15:00).
        var api = ForStarts(_ => 0m);
        var end = Now.AddMinutes(30);
        Session S(DateTimeOffset until) => new() { Id = "s1", StartDate = Now, EndDate = until, SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName }, Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([S(end)], [S(end.AddMinutes(30))]);
        api.GetUpdatedPriceAsync("s1", 900, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.40", EndDate = end.AddMinutes(15) });
        api.GetUpdatedPriceAsync("s1", 1800, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.40", EndDate = end.AddMinutes(30) });

        var quote = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 15);
        await Assert.That(quote).Contains("The same 0.40 PLN covers until 16:00, so it will be extended until then");

        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([S(end)], [S(end.AddMinutes(30))]);
        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 15, confirmedCost: 0.40m);

        await Assert.That(text).Contains("Extended until 16:00 instead of 15:45: it cost the same.");
        await api.Received(1).UpdateParkingDurationAsync(Arg.Is<UpdateParkingDurationRequest>(r => r != null && r.NewEnd == end.AddMinutes(30)), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task The_same_price_search_is_bounded_and_a_failure_only_drops_the_suggestion()
    {
        var api = ForStarts(minutes => minutes <= 60 ? 0.40m : 0.80m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>()).Returns(ReadToolTests.Curve(ParkingId, ParkingName, [0.40m, 0.80m, 1.20m]));
        await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 15);
        var quotes = api.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IApcoaFlowApi.GetPriceAsync));
        await Assert.That(quotes).IsLessThanOrEqualTo(2).Because("the quote itself and ONE check of the table's answer — no searching");

        var failing = ForStarts(_ => 4m);
        failing.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>()).Returns(ReadToolTests.Curve(ParkingId, ParkingName, [4m, 4m, 10m]));
        failing.GetPriceAsync(Arg.Is<PriceQuery>(q => q!.Duration > 60 * 60), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("429"));
        var text = await FakeApi.Tools(failing).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60);
        await Assert.That(text).Contains("costs 4.00 PLN");
        await Assert.That(text).DoesNotContain("For the same");
    }

    [Test]
    public async Task No_same_price_suggestion_when_a_minute_more_costs_more()
    {
        var api = ForStarts(minutes => 1m + minutes / 60);

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 59);

        await Assert.That(text).DoesNotContain("For the same");
    }

    [Test]
    public async Task Paid_start_with_the_confirmed_cost_starts()
    {
        var api = ForStarts(_ => 5m);

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60, confirmedCost: 5.00m);

        await Assert.That(text).StartsWith("Started:");
        await Assert.That(text).Contains("5.00 PLN, charged at start");
    }

    [Test]
    public async Task Paid_start_with_an_outdated_cost_starts_nothing()
    {
        var api = ForStarts(_ => 6m);

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60, confirmedCost: 5m);

        await Assert.That(text).StartsWith("The price changed");
        await NoStart(api);
    }

    [Test]
    public async Task Any_cost_in_any_currency_starts_once_the_user_confirms_it()
    {
        // No cost limit: the user confirms every paid stay. A parking in Austria quotes in euros.
        var api = ForStarts(_ => 150m);
        FakeApi.Quotes(api, _ => 150m, currency: "EUR");

        var quote = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60);
        await Assert.That(quote).Contains("costs 150.00 EUR");
        await Assert.That(quote).Contains("confirmedCost=150.00 (EUR)");
        await NoStart(api);

        var confirmed = ForStarts(_ => 150m);
        FakeApi.Quotes(confirmed, _ => 150m, currency: "EUR");
        var started = await FakeApi.Tools(confirmed).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60, confirmedCost: 150m);
        await Assert.That(started).StartsWith("Started:");
        await Assert.That(started).Contains("150.00 EUR, charged at start");
    }

    [Test]
    public async Task Free_only_at_a_paid_parking_starts_nothing_and_gives_the_price()
    {
        var api = ForStarts(_ => 3m);

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).Contains("isn't free for ABC12345 right now: 30 min costs 3.00 PLN");
        await NoStart(api);
    }

    [Test]
    public async Task Free_only_longer_than_the_free_window_starts_nothing()
    {
        var api = ForStarts(minutes => minutes <= 90 ? 0m : 2m);
        api.GetSpaceAsync(ParkingId, Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ReadToolTests.Curve(ParkingId, ParkingName, [0m, 2m, 6m], hint: 90));

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 120);

        await Assert.That(text).Contains("free for ABC12345 only up to 1 h 30 min right now");
        await NoStart(api);
    }

    [Test]
    [Arguments("applePay", "saved")]
    [Arguments("visa", "hostedCheckout")]
    public async Task A_default_that_isnt_a_saved_card_refuses_a_paid_start(string type, string flow)
    {
        var api = ForStarts(_ => 5m, defaultMethod: new PaymentMethod
        {
            Id = "x", Type = type, Identifier = "****1", IsDefault = true, Flow = flow, RequiredAction = "none", Availability = "available",
        });

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 30, confirmedCost: 5m);

        await Assert.That(text).Contains("Set a saved card as the default in the APCOA Flow app");
        await NoStart(api);
    }

    [Test]
    public async Task A_free_start_works_with_any_default_method_and_sends_its_id()
    {
        var api = ForStarts(_ => 0m, defaultMethod: new PaymentMethod
        {
            Id = "apple", Type = "applePay", Identifier = "****1", IsDefault = true, Flow = "saved", RequiredAction = "none", Availability = "available",
        });

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).StartsWith("Started:");
        await api.Received(1).StartParkingAsync(Arg.Is<StartParkingRequest>(r => r!.PaymentMethodId == "apple"), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task A_free_stay_longer_than_the_searched_day_starts_when_its_quote_is_free()
    {
        var api = ForStarts(_ => 0m);

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 2000);

        await Assert.That(text).StartsWith("Started:");
    }

    [Test]
    public async Task A_start_accepted_but_not_confirmable_says_dont_start_again()
    {
        var api = ForStarts(_ => 5m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromResult(new List<Session>()),
            _ => throw new HttpRequestException("connection reset"));

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60, confirmedCost: 5m);

        await Assert.That(text).Contains("couldn't confirm it afterwards. Don't start again");
        await api.Received(1).StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    private static ApcoaFlowUnconfirmedException NoAnswer() => new(new TimeoutException());

    [Test]
    public async Task A_start_without_an_answer_is_reported_as_started_when_the_session_runs()
    {
        var api = ForStarts(_ => 0m);
        api.StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(NoAnswer());
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([], [], [StartedSession()]); // shows up a moment later

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).StartsWith("Started:");
        await api.Received(1).StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)] // a server error on a start doesn't prove that nothing started
    public async Task A_start_without_an_answer_or_a_session_says_dont_start_again(bool serverError)
    {
        var api = ForStarts(_ => 0m);
        Exception failure = serverError
            ? await ApiException.Create(new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/api/v1/sessions/startParking"),
                HttpMethod.Post, new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") }, new RefitSettings())
            : NoAnswer();
        api.StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).Contains("didn't confirm the start");
        await Assert.That(text).Contains("Don't start again");
        await api.Received(1).StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_extension_without_an_answer_is_judged_by_the_sessions_end(bool applied)
    {
        var api = ForStarts(_ => 0m);
        var extended = StartedSession();
        if (applied) extended.EndDate = Now.AddHours(3);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([StartedSession()], [extended]);
        api.GetUpdatedPriceAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => new PriceQuote { TotalPrice = "PLN 0.00", EndDate = Now.AddMinutes(30).AddSeconds(ci.ArgAt<int>(1)) });
        api.UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(NoAnswer());

        var text = await FakeApi.Tools(api).ExtendSessionAsync("new-session", ParkingName, 30);

        if (applied)
            await Assert.That(text).StartsWith("Extended:");
        else
            await Assert.That(text).Contains("didn't confirm extending").And.Contains("Don't extend again");
        await api.Received(1).UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_end_without_an_answer_is_only_reported_as_ended_when_the_session_is_gone(bool gone)
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([StartedSession()], gone ? [] : [StartedSession()]);
        api.StopParkingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(NoAnswer());
        api.GetSessionsHistoryDetailsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new SessionsHistoryDetails { TotalPrice = "PLN 0.00" });

        var text = await FakeApi.Tools(api).EndSessionAsync("new-session", ParkingName);

        if (gone)
            await Assert.That(text).StartsWith("Ended the session");
        else
            await Assert.That(text).Contains("may still be running").And.Contains("Call end_session again");
    }

    [Test]
    public async Task An_unreadable_price_is_a_plain_tool_error()
    {
        var api = ForStarts(_ => 0m);
        api.GetPriceAsync(Arg.Any<PriceQuery>(), Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 5,00" });

        var ex = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60));

        await Assert.That(ex!.Message).Contains("price in a format this server can't read");
        await NoStart(api);
    }

    [Test]
    public async Task A_running_session_for_the_plate_refuses_and_names_it()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "running-1", StartDate = Now.AddMinutes(-5), EndDate = Now.AddMinutes(25),
                Space = new SessionSpace { Name = "Biedronka Opole" }, Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } },
        ]);

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 30);

        await Assert.That(text).Contains("already has a running session: [running-1] Biedronka Opole");
        await NoStart(api);
    }

    [Test]
    public async Task A_start_that_needs_a_payment_action_ends_whatever_began()
    {
        var api = ForStarts(_ => 5m);
        api.StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new StartParkingResponse { ClientSecret = "secret", PendingId = "p" });

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 60, confirmedCost: 5m);

        await Assert.That(text).Contains("needs a confirmation step");
        await Assert.That(text).Contains("(new-session) was ended at once");
        await api.Received(1).StopParkingAsync("new-session", Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task A_pending_paid_start_is_followed_until_it_completes()
    {
        // A paid pre-pay start answers {id: null, pendingId} and starts asynchronously (2026-11-27).
        var api = ForStarts(_ => 1m);
        api.StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new StartParkingResponse { PendingId = "pend-1" });
        api.GetPendingStartAsync("pend-1", Arg.Any<CancellationToken>())
            .Returns(new PendingStartStatus { Status = "completed", SessionId = "new-session" });

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 15, confirmedCost: 1m);

        await Assert.That(text).StartsWith("Started: [new-session]");
        await Assert.That(text).Contains("1.00 PLN, charged at start");
        await api.DidNotReceive().StopParkingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task A_failed_pending_start_says_nothing_is_running()
    {
        var api = ForStarts(_ => 1m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);
        api.StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new StartParkingResponse { PendingId = "pend-1" });
        api.GetPendingStartAsync("pend-1", Arg.Any<CancellationToken>())
            .Returns(new PendingStartStatus { Status = "failed", FailureReason = "card declined" });

        var text = await FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 15, confirmedCost: 1m);

        await Assert.That(text).Contains("didn't start the session");
        await Assert.That(text).Contains("card declined");
        await Assert.That(text).Contains("Nothing is running.");
    }

    [Test]
    public async Task A_start_answer_without_a_running_session_is_never_reported_as_started()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var text = await FakeApi.Tools(api).StartFreeSessionAsync(ParkingId, ParkingName, "ABC12345", 15);

        await Assert.That(text).Contains("isn't running yet");
    }

    [Test]
    public async Task Duplicate_start_error_from_the_API_comes_back_as_a_plain_message()
    {
        var api = ForStarts(_ => 0m);
        api.StartParkingAsync(Arg.Any<StartParkingRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(await ApiException.Create(new HttpRequestMessage(HttpMethod.Post, "https://x/api/v1/sessions/startParking"), HttpMethod.Post,
                new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"code":"ParkingSessionInvalidArgument","message":"The session for the same license plate has already been started."}"""),
                }, new RefitSettings()));

        var ex = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => FakeApi.Tools(api).StartSessionAsync(ParkingId, ParkingName, "ABC12345", 30));

        await Assert.That(ex!.Message).Contains("The session for the same license plate has already been started.");
    }

    [Test]
    public async Task End_stops_then_reports_the_billed_cost()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, SessionCanBeStopped = true, Space = new SessionSpace { Name = ParkingName },
                Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } },
        ]);
        api.GetSessionsHistoryDetailsAsync("s1", Arg.Any<CancellationToken>())
            .Returns(new SessionsHistoryDetails { Id = "s1", TotalPrice = "PLN 1.00", IsSessionActive = false, State = "billed" });

        var text = await FakeApi.Tools(api).EndSessionAsync("s1", ParkingName);

        await api.Received(1).StopParkingAsync("s1", Arg.Any<CancellationToken>());
        await Assert.That(text).IsEqualTo($"Ended the session at {ParkingName} (ABC12345). Final cost: 1.00 PLN.");
    }

    [Test]
    public async Task End_waits_for_a_settled_bill_before_reporting_the_cost()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, SessionCanBeStopped = true, Space = new SessionSpace { Name = ParkingName },
                Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } },
        ]);
        // Right after a post-pay stop the total isn't there yet (2026-11-27), then it is.
        api.GetSessionsHistoryDetailsAsync("s1", Arg.Any<CancellationToken>()).Returns(
            new SessionsHistoryDetails { Id = "s1", TotalPrice = null, IsSessionActive = false },
            new SessionsHistoryDetails { Id = "s1", TotalPrice = "PLN 0.00", IsSessionActive = false, State = "billed" });

        var text = await FakeApi.Tools(api).EndSessionAsync("s1", ParkingName);

        await Assert.That(text).EndsWith("Final cost: 0.00 PLN.");
    }

    [Test]
    public async Task End_of_an_unknown_session_says_so_without_calling_stop()
    {
        var api = ForStarts(_ => 0m);

        var text = await FakeApi.Tools(api).EndSessionAsync("nope", ParkingName);

        await Assert.That(text).Contains("No running session has that id");
        await api.DidNotReceive().StopParkingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Extend_free_sends_the_quoted_end_with_the_default_card()
    {
        var api = ForStarts(_ => 0m);
        var end = Now.AddMinutes(30);
        Session S(DateTimeOffset until) => new() { Id = "s1", StartDate = Now, EndDate = until, SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName }, Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([S(end)], [S(end.AddMinutes(30))]);
        api.GetUpdatedPriceAsync("s1", 1800, Arg.Any<CancellationToken>())
            .Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = end.AddMinutes(30) });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 30);

        await Assert.That(text).StartsWith("Extended:");
        await api.Received(1).UpdateParkingDurationAsync(Arg.Is<UpdateParkingDurationRequest>(r =>
            r!.SessionId == "s1" && r.NewEnd == end.AddMinutes(30) && r.PaymentMethodId == CardId), Arg.Any<CancellationToken>());
    }


    [Test]
    public async Task Extend_done_but_not_rereadable_says_dont_extend_again()
    {
        var api = ForStarts(_ => 0m);
        var session = new Session { Id = "s1", StartDate = Now, EndDate = Now.AddMinutes(30), SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromResult(new List<Session> { session }),
            _ => throw new HttpRequestException("502"));
        api.GetUpdatedPriceAsync("s1", 1800, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = Now.AddMinutes(60) });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 30);

        await Assert.That(text).Contains("Don't extend again");
        await Assert.That(text).Contains("isn't showing yet");
        await api.Received(1).UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Extend_accepted_but_the_new_end_never_shows_says_dont_extend_again()
    {
        var api = ForStarts(_ => 0m);
        var session = new Session { Id = "s1", StartDate = Now, EndDate = Now.AddMinutes(30), SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([session]);
        api.GetUpdatedPriceAsync("s1", 1800, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = Now.AddMinutes(60) });
        api.UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>())
            .Returns(ExtendAnswer(new UpdateParkingDurationResponse { Status = "pending", PendingId = "p1" }));

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 30);

        await Assert.That(text).Contains("accepted extending the session");
        await Assert.That(text).Contains("Don't extend again");
    }

    [Test]
    public async Task A_one_minute_extension_that_never_applies_isnt_reported_as_extended()
    {
        var api = ForStarts(_ => 0m);
        var end = Now.AddMinutes(30);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, EndDate = end, SessionCanBeExtended = true, Space = new SessionSpace { Id = ParkingId, Name = ParkingName } },
        ]);
        api.GetUpdatedPriceAsync("s1", 60, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = end.AddMinutes(1) });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 1);

        await Assert.That(text).Contains("isn't showing yet");
    }

    [Test]
    public async Task A_paid_extension_whose_pending_payment_fails_says_so()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, EndDate = Now.AddMinutes(30), SessionCanBeExtended = true, Space = new SessionSpace { Id = ParkingId, Name = ParkingName } },
        ]);
        api.GetUpdatedPriceAsync("s1", 900, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.40", EndDate = Now.AddMinutes(45) });
        api.UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>())
            .Returns(ExtendAnswer(new UpdateParkingDurationResponse { Status = "awaitingPayment", PendingId = "p1" }));
        api.GetPendingStartAsync("p1", Arg.Any<CancellationToken>()).Returns(new PendingStartStatus { Status = "failed", FailureReason = "card declined" });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 15, confirmedCost: 0.40m);

        await Assert.That(text).Contains("didn't extend the session");
        await Assert.That(text).Contains("card declined");
    }

    [Test]
    public async Task A_paid_extension_awaiting_payment_is_reported_once_the_new_end_shows()
    {
        var api = ForStarts(_ => 0m);
        Session S(int minutes) => new() { Id = "s1", StartDate = Now, EndDate = Now.AddMinutes(minutes), SessionCanBeExtended = true,
            Space = new SessionSpace { Id = ParkingId, Name = ParkingName } };
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([S(30)], [S(30)], [S(45)]);
        api.GetUpdatedPriceAsync("s1", 900, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.40", EndDate = Now.AddMinutes(45) });
        api.UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>())
            .Returns(ExtendAnswer(new UpdateParkingDurationResponse { Status = "awaitingPayment", PendingId = "p1" }));
        api.GetPendingStartAsync("p1", Arg.Any<CancellationToken>()).Returns(new PendingStartStatus { Status = "completed", SessionId = "s1" });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 15, confirmedCost: 0.40m);

        await Assert.That(text).StartsWith("Extended:");
        await Assert.That(text).Contains("until 15:45");
    }

    [Test]
    public async Task Extend_with_a_failure_reason_says_it_wasnt_extended()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, EndDate = Now.AddMinutes(30), SessionCanBeExtended = true, Space = new SessionSpace { Id = ParkingId, Name = ParkingName } },
        ]);
        api.GetUpdatedPriceAsync("s1", 1800, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 0.00", EndDate = Now.AddMinutes(60) });
        api.UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>())
            .Returns(ExtendAnswer(new UpdateParkingDurationResponse { Status = "failed", FailureReason = "card declined" }));

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 30);

        await Assert.That(text).Contains("didn't extend the session");
        await Assert.That(text).Contains("card declined");
    }

    [Test]
    public async Task End_with_an_unreadable_bill_still_reports_the_session_ended()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, SessionCanBeStopped = true, Space = new SessionSpace { Name = ParkingName },
                Vehicle = new SessionVehicle { LicensePlate = "ABC12345" } },
        ]);
        api.GetSessionsHistoryDetailsAsync("s1", Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException("500"));

        var text = await FakeApi.Tools(api).EndSessionAsync("s1", ParkingName);

        await Assert.That(text).Contains("Ended the session");
        await Assert.That(text).Contains("final cost isn't available yet");
    }

    [Test]
    public async Task Extend_paid_first_returns_the_price()
    {
        var api = ForStarts(_ => 0m);
        api.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Session { Id = "s1", StartDate = Now, EndDate = Now.AddMinutes(30), SessionCanBeExtended = true, Space = new SessionSpace { Id = ParkingId, Name = ParkingName } },
        ]);
        api.GetUpdatedPriceAsync("s1", 3600, Arg.Any<CancellationToken>()).Returns(new PriceQuote { TotalPrice = "PLN 4.00" });

        var text = await FakeApi.Tools(api).ExtendSessionAsync("s1", ParkingName, 60);

        await Assert.That(text).Contains("costs 4.00 PLN");
        await Assert.That(text).Contains("confirmedCost=4.00");
        await api.DidNotReceive().UpdateParkingDurationAsync(Arg.Any<UpdateParkingDurationRequest>(), Arg.Any<CancellationToken>());
    }

    private static MapSpace Pin(string id, double lat, double lon, GeoBorder? outline = null) =>
        new() { Id = id, Name = $"Parking {id}", Coordinates = new Coordinates(lat, lon), GeoBorder = outline };

    [Test]
    public async Task Here_with_two_parkings_too_close_to_call_lists_them_and_starts_nothing()
    {
        var api = ForStarts(_ => 0m);
        api.GetSpacesByBoundingBoxAsync(Arg.Any<BoundingBoxQuery>(), Arg.Any<CancellationToken>())
            .Returns([Pin("a", 50.0001, 18.0), Pin("b", 50.0003, 18.0)]); // ~11 m and ~33 m

        var text = await FakeApi.Tools(api).StartFreeSessionHereAsync(50.0, 18.0, "ABC12345");

        await Assert.That(text).Contains("too close to tell apart by GPS");
        await Assert.That(text).Contains("[a] Parking a");
        await Assert.That(text).Contains("[b] Parking b");
        await NoStart(api);
    }

    [Test]
    public async Task Here_inside_one_outline_starts_there_even_with_a_closer_pin_nearby()
    {
        var api = ForStarts(_ => 0m);
        var square = new GeoBorder { Coordinates = [new(49.9999, 17.9999), new(49.9999, 18.0001), new(50.0001, 18.0001), new(50.0001, 17.9999), new(49.9999, 17.9999)] };
        api.GetSpacesByBoundingBoxAsync(Arg.Any<BoundingBoxQuery>(), Arg.Any<CancellationToken>())
            .Returns([Pin("pin", 50.00005, 18.0), Pin(ParkingId, 50.0008, 18.0, square)]);

        var text = await FakeApi.Tools(api).StartFreeSessionHereAsync(50.0, 18.0, "ABC12345");

        await Assert.That(text).StartsWith($"Nearest parking: Parking {ParkingId}.");
        await api.Received(1).StartParkingAsync(Arg.Is<StartParkingRequest>(r => r!.SpaceId == ParkingId), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Here_with_one_clearly_nearest_parking_starts_there()
    {
        var api = ForStarts(_ => 0m);
        api.GetSpacesByBoundingBoxAsync(Arg.Any<BoundingBoxQuery>(), Arg.Any<CancellationToken>())
            .Returns([Pin(ParkingId, 50.0002, 18.0), Pin("far", 50.0015, 18.0)]);

        var text = await FakeApi.Tools(api).StartFreeSessionHereAsync(50.0, 18.0, "ABC12345");

        await Assert.That(text).StartsWith($"Nearest parking: Parking {ParkingId} (22 m away).");
    }
}
