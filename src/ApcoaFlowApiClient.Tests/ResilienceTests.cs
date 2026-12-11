using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Auth;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace ApcoaFlowApiClient.Tests;

/// <summary>Time limits, retries and slow sign-ins, through the real client (Refit, auth, pipelines) over a fake network.</summary>
public class ResilienceTests
{
    public enum Fault { ConnectFailed, ConnectionDropped, Timeout, BodyStalls, Http503, Http503RetryAfter, Http429, Http403, Http404 }

    public enum Call { Read, Start, Extend, Stop }

    private delegate Task<HttpResponseMessage> Answer(int number, CancellationToken ct);

    /// <summary>Answers by kind of call; <c>number</c> counts from 1 per kind. Default: everything works at once.</summary>
    private sealed class Network : DelegatingHandler
    {
        private int _api, _login, _refresh;
        public int ApiCalls => _api;
        public int LoginCalls => _login;
        public int RefreshCalls => _refresh;
        public ConcurrentQueue<string> ApiBodies { get; } = new();
        public Answer Api = (_, _) => Task.FromResult(Json("[]"));
        public Answer Login = (n, _) => Task.FromResult(Token($"login-{n}"));
        public Answer Refresh = (n, _) => Task.FromResult(Token($"refresh-{n}"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            HttpResponseMessage response;
            if (request.RequestUri!.AbsolutePath != "/connect/token")
            {
                ApiBodies.Enqueue(body);
                response = await Api(Interlocked.Increment(ref _api), ct);
            }
            else if (body.Contains("grant_type=refresh_token"))
                response = await Refresh(Interlocked.Increment(ref _refresh), ct);
            else
                response = await Login(Interlocked.Increment(ref _login), ct);
            response.RequestMessage = request;
            return response;
        }
    }

    /// <summary>Headers arrived, the body never does.</summary>
    private sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct) =>
            await Task.Delay(Timeout.Infinite, ct);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = FakeNetwork.Json(json) };

    private static HttpResponseMessage Token(string access, int expiresIn = 3600) =>
        Json($$"""{"access_token":"{{access}}","token_type":"Bearer","expires_in":{{expiresIn}},"refresh_token":"R"}""");

    private static async Task<HttpResponseMessage> After(TimeSpan delay, HttpResponseMessage response, CancellationToken ct)
    {
        await Task.Delay(delay, ct);
        return response;
    }

    private static async Task<HttpResponseMessage> Fail(Fault fault, CancellationToken ct)
    {
        switch (fault)
        {
            case Fault.ConnectFailed: throw new HttpRequestException(HttpRequestError.ConnectionError, "refused");
            case Fault.ConnectionDropped: throw new HttpRequestException(HttpRequestError.ResponseEnded, "dropped");
            case Fault.Timeout: await Task.Delay(Timeout.Infinite, ct); throw new UnreachableException();
            case Fault.BodyStalls: return new(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) };
            case Fault.Http503RetryAfter:
                var later = Json("{}", HttpStatusCode.ServiceUnavailable);
                later.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
                return later;
            case Fault.Http503: return Json("{}", HttpStatusCode.ServiceUnavailable);
            case Fault.Http429: return Json("{}", HttpStatusCode.TooManyRequests);
            case Fault.Http403: return Json("""{"code":"Forbidden"}""", HttpStatusCode.Forbidden);
            default: return Json("{}", HttpStatusCode.NotFound);
        }
    }

    private static Answer FailFirst(Fault fault, int times, string then = "[]") =>
        (n, ct) => n <= times ? Fail(fault, ct) : Task.FromResult(Json(then));

    private static ServiceProvider Build(Network network, Action<ApcoaFlowResilienceOptions>? configure = null,
        Action<ApcoaFlowRateLimitOptions>? rateLimit = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IApcoaFlowCredentialProvider>(new Static());
        services.AddApcoaFlowApiClient(b => b.ConfigurePrimaryHttpMessageHandler(() => new Shared(network)));
        services.Configure<ApcoaFlowResilienceOptions>(o =>
        {
            o.AttemptTimeout = TimeSpan.FromMilliseconds(400);
            o.TotalTimeout = TimeSpan.FromSeconds(3);
            o.MaxRetryDelay = TimeSpan.FromMilliseconds(20);
            configure?.Invoke(o);
        });
        if (rateLimit is not null) services.Configure(rateLimit);
        return services.BuildServiceProvider();
    }

    /// <summary>Each pipeline gets its own primary handler, all answering from the same network.</summary>
    private sealed class Shared(Network network) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _invoker = new(network, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => _invoker.SendAsync(request, ct);
    }

    private sealed class Static : IApcoaFlowCredentialProvider
    {
        public ApcoaFlowCredentials GetCredentials() => TestClient.Account;
    }

    private static async Task Run(IServiceProvider services, Call call, CancellationToken ct = default)
    {
        var api = services.GetRequiredService<IApcoaFlowApi>();
        switch (call)
        {
            case Call.Read: await api.GetSessionsAsync(ct); break;
            case Call.Start: await api.StartParkingAsync(new StartParkingRequest { SpaceId = "s" }, "key-1", ct); break;
            case Call.Stop: await api.StopParkingAsync("x", ct); break;
            case Call.Extend:
                var answer = await api.UpdateParkingDurationAsync(new UpdateParkingDurationRequest { SessionId = "x" }, ct);
                if (!answer.IsSuccessStatusCode) throw answer.Error!;
                break;
        }
    }

    private static async Task<Exception?> Catch(Func<Task> call)
    {
        try { await call(); return null; }
        catch (Exception ex) { return ex; }
    }

    private static bool Has<T>(Exception? ex) where T : Exception => ApcoaFlowAuthErrors.Find<T>(ex) is not null;

    // ── Retries ────────────────────────────────────────────────────────────────────────────────

    [Test]
    [Arguments(Fault.ConnectFailed)]
    [Arguments(Fault.ConnectionDropped)]
    [Arguments(Fault.Timeout)]
    [Arguments(Fault.BodyStalls)]
    [Arguments(Fault.Http503)]
    [Arguments(Fault.Http503RetryAfter)] // Retry-After is ignored: it would break the time limit
    public async Task Reads_are_retried_twice(Fault fault)
    {
        var network = new Network { Api = FailFirst(fault, 2) };
        await using var services = Build(network);

        await Run(services, Call.Read);

        await Assert.That(network.ApiCalls).IsEqualTo(3);
    }

    [Test]
    [MatrixDataSource]
    public async Task Starts_and_extensions_are_never_repeated_once_APCOA_may_have_seen_them(
        [Matrix(Call.Start, Call.Extend)] Call call,
        [Matrix(Fault.ConnectionDropped, Fault.Timeout, Fault.BodyStalls, Fault.Http503)] Fault fault)
    {
        var network = new Network { Api = FailFirst(fault, 1, "{}") };
        await using var services = Build(network, o => o.TotalTimeout = TimeSpan.FromSeconds(1));

        var error = await Catch(() => Run(services, call));

        await Assert.That(network.ApiCalls).IsEqualTo(1);
        if (fault == Fault.Http503)
            await Assert.That(Has<ApiException>(error)).IsTrue(); // the tools treat a 5xx start as unconfirmed too
        else
            await Assert.That(Has<ApcoaFlowUnconfirmedException>(error)).IsTrue();
    }

    [Test]
    [Arguments(Call.Start)]
    [Arguments(Call.Extend)]
    [Arguments(Call.Stop)]
    public async Task A_change_whose_connection_was_never_made_is_retried_and_never_called_unconfirmed(Call call)
    {
        var network = new Network { Api = FailFirst(Fault.ConnectFailed, 1, "{}") };
        await using var services = Build(network);
        await Run(services, call);
        await Assert.That(network.ApiCalls).IsEqualTo(2);
        await Assert.That(network.ApiBodies.Distinct().Count()).IsEqualTo(1); // the body is sent again in full

        await using var down = Build(new Network { Api = FailFirst(Fault.ConnectFailed, int.MaxValue) });
        var error = await Catch(() => Run(down, call));
        await Assert.That(Has<HttpRequestException>(error)).IsTrue();
        await Assert.That(Has<ApcoaFlowUnconfirmedException>(error)).IsFalse();
    }

    [Test]
    public async Task A_start_gets_the_whole_time_limit_for_its_one_attempt()
    {
        var network = new Network { Api = (_, ct) => After(TimeSpan.FromMilliseconds(900), Json("""{"id":"x"}"""), ct) };
        await using var services = Build(network); // an attempt at a read gets 0.4 s

        await Run(services, Call.Start);

        await Assert.That(network.ApiCalls).IsEqualTo(1);
    }

    [Test]
    public async Task A_stop_is_repeated_once()
    {
        var network = new Network { Api = FailFirst(Fault.Timeout, 1, "{}") };
        await using var services = Build(network);
        await Run(services, Call.Stop);
        await Assert.That(network.ApiCalls).IsEqualTo(2);

        var silent = new Network { Api = FailFirst(Fault.Timeout, int.MaxValue) };
        await using var services2 = Build(silent);
        await Assert.That(Has<ApcoaFlowUnconfirmedException>(await Catch(() => Run(services2, Call.Stop)))).IsTrue();
        await Assert.That(silent.ApiCalls).IsEqualTo(2);
    }

    [Test]
    [Arguments(Fault.Http429)]
    [Arguments(Fault.Http403)]
    [Arguments(Fault.Http404)]
    public async Task Other_answers_are_not_retried(Fault fault)
    {
        var network = new Network { Api = FailFirst(fault, int.MaxValue) };
        await using var services = Build(network);

        await Assert.That(Has<ApiException>(await Catch(() => Run(services, Call.Read)))).IsTrue();
        await Assert.That(network.ApiCalls).IsEqualTo(1);
    }

    [Test]
    public async Task MaxRetries_zero_turns_retries_off()
    {
        var network = new Network { Api = FailFirst(Fault.Http503, int.MaxValue) };
        await using var services = Build(network, o => o.MaxRetries = 0);
        await Catch(() => Run(services, Call.Read));
        await Assert.That(network.ApiCalls).IsEqualTo(1);
    }

    // ── Time limits ────────────────────────────────────────────────────────────────────────────

    [Test]
    public async Task The_total_limit_cuts_the_retries_short()
    {
        var network = new Network { Api = FailFirst(Fault.Timeout, int.MaxValue) };
        await using var services = Build(network, o => o.TotalTimeout = TimeSpan.FromMilliseconds(600));
        await services.GetRequiredService<TokenStore>().GetAccessTokenAsync(TestClient.Account, default);

        var error = await Catch(() => Run(services, Call.Read));

        await Assert.That(Has<ApcoaFlowTimeoutException>(error)).IsTrue();
        await Assert.That(network.ApiCalls).IsEqualTo(2); // three attempts of 0.4 s don't fit in 0.6 s
    }

    [Test]
    public async Task A_start_that_never_left_the_rate_limit_queue_is_a_plain_timeout()
    {
        var network = new Network { Api = FailFirst(Fault.Timeout, 0, "{}") };
        await using var services = Build(network, o => o.TotalTimeout = TimeSpan.FromMilliseconds(500), limit =>
        {
            limit.TokenLimit = 1; // the sign-in takes it
            limit.ReplenishmentPeriod = TimeSpan.FromSeconds(30);
        });

        var error = await Catch(() => Run(services, Call.Start));

        await Assert.That(network.ApiCalls).IsEqualTo(0);
        await Assert.That(Has<ApcoaFlowTimeoutException>(error)).IsTrue();
        await Assert.That(Has<ApcoaFlowUnconfirmedException>(error)).IsFalse();
    }

    [Test]
    public async Task The_callers_cancellation_is_neither_retried_nor_a_timeout()
    {
        var reached = new TaskCompletionSource();
        var network = new Network { Api = (_, ct) => { reached.TrySetResult(); return Fail(Fault.Timeout, ct); } };
        await using var services = Build(network, o => o.TotalTimeout = TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource();
        var call = Catch(() => Run(services, Call.Start, cts.Token));
        await reached.Task;
        await cts.CancelAsync();

        var error = await call;

        await Assert.That(Has<OperationCanceledException>(error)).IsTrue();
        await Assert.That(Has<ApcoaFlowUnconfirmedException>(error)).IsFalse();
        await Assert.That(network.ApiCalls).IsEqualTo(1);
    }

    // ── Sign-in ────────────────────────────────────────────────────────────────────────────────

    [Test]
    public async Task A_slow_sign_in_goes_on_after_the_caller_gave_up_and_the_next_call_uses_it()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        var network = new Network { Login = (_, ct) => answer.Task.WaitAsync(ct) };
        await using var services = Build(network, o => o.LoginWait = TimeSpan.FromMilliseconds(200));

        await Assert.That(Has<ApcoaFlowSignInPendingException>(await Catch(() => Run(services, Call.Read)))).IsTrue();
        await Assert.That(network.ApiCalls).IsEqualTo(0);
        answer.SetResult(Token("late"));
        await Run(services, Call.Read);

        await Assert.That(network.LoginCalls).IsEqualTo(1);
        await Assert.That(network.ApiCalls).IsEqualTo(1);
    }

    [Test]
    public async Task The_sign_ins_time_is_not_taken_from_the_request()
    {
        var network = new Network { Login = (_, ct) => After(TimeSpan.FromMilliseconds(900), Token("A"), ct) };
        await using var services = Build(network, o => o.TotalTimeout = TimeSpan.FromMilliseconds(500));

        await Run(services, Call.Read);

        await Assert.That(network.ApiCalls).IsEqualTo(1);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task A_silent_sign_in_gets_a_second_one_and_the_first_answer_counts(int winner)
    {
        var loserCancelled = new TaskCompletionSource();
        var network = new Network();
        network.Login = async (n, ct) =>
        {
            if (n == winner)
            {
                while (network.LoginCalls < 2) await Task.Delay(10, ct);
                return Token($"login-{n}");
            }
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { loserCancelled.TrySetResult(); }
            throw new UnreachableException();
        };
        await using var services = Build(network, o => o.SecondLoginAfter = TimeSpan.FromMilliseconds(150));

        var token = await services.GetRequiredService<TokenStore>().GetAccessTokenAsync(TestClient.Account, default);

        await Assert.That(token).IsEqualTo($"login-{winner}");
        await loserCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(network.LoginCalls).IsEqualTo(2);
    }

    [Test]
    public async Task A_rejected_password_or_a_server_error_gets_no_second_sign_in()
    {
        foreach (var (status, kind) in new[] { (HttpStatusCode.BadRequest, TokenGrantOutcomeKind.Rejected), (HttpStatusCode.BadGateway, TokenGrantOutcomeKind.ApiError) })
        {
            var network = new Network { Login = (_, _) => Task.FromResult(Json("""{"error":"invalid_grant"}""", status)) };
            await using var services = Build(network);
            var outcome = await services.GetRequiredService<TokenStore>().SignInAsync(TestClient.Account, default);
            await Assert.That(outcome.Kind).IsEqualTo(kind);
            await Assert.That(network.LoginCalls).IsEqualTo(1);
        }
    }

    [Test]
    public async Task A_sign_in_is_given_up_after_its_limit_and_the_next_call_starts_a_new_one()
    {
        var network = new Network { Login = (n, ct) => n <= 2 ? Fail(Fault.Timeout, ct) : Task.FromResult(Token("A")) };
        await using var services = Build(network, o =>
        {
            o.SecondLoginAfter = TimeSpan.FromMilliseconds(100);
            o.LoginTimeout = TimeSpan.FromMilliseconds(400);
            o.LoginWait = o.LoginTimeout;
        });

        await Assert.That(Has<ApcoaFlowAuthUnavailableException>(await Catch(() => Run(services, Call.Read)))).IsTrue();
        await Run(services, Call.Read);

        await Assert.That(network.LoginCalls).IsEqualTo(3);
    }

    [Test]
    public async Task The_sign_in_page_waits_longer_than_a_call_and_its_token_is_reused()
    {
        var network = new Network { Login = (_, ct) => After(TimeSpan.FromMilliseconds(600), Token("A"), ct) };
        await using var services = Build(network, o => o.LoginWait = TimeSpan.FromMilliseconds(100));

        var outcome = await services.GetRequiredService<IApcoaFlowLoginValidator>().ValidateAsync(TestClient.Account);
        await Run(services, Call.Read);

        await Assert.That(outcome.Kind).IsEqualTo(TokenGrantOutcomeKind.Ok);
        await Assert.That(network.LoginCalls).IsEqualTo(1);
    }

    [Test]
    public async Task The_sign_in_page_checks_the_password_even_when_a_token_is_cached()
    {
        var network = new Network();
        await using var services = Build(network);
        await Run(services, Call.Read);

        await services.GetRequiredService<IApcoaFlowLoginValidator>().ValidateAsync(TestClient.Account);

        await Assert.That(network.LoginCalls).IsEqualTo(2);
    }

    [Test]
    public async Task A_refresh_is_retried_once_before_signing_in_again()
    {
        var network = new Network
        {
            Login = (n, _) => Task.FromResult(Token($"login-{n}", expiresIn: 60)), // inside the renewal margin: always renewed
            Refresh = (n, _) => Task.FromResult(n == 2 ? Token("refreshed") : Json("{}", HttpStatusCode.BadGateway)),
        };
        await using var services = Build(network);
        var store = services.GetRequiredService<TokenStore>();
        await store.GetAccessTokenAsync(TestClient.Account, default);

        await Assert.That(await store.GetAccessTokenAsync(TestClient.Account, default)).IsEqualTo("refreshed");

        await Assert.That(network.RefreshCalls).IsEqualTo(2);
        await Assert.That(network.LoginCalls).IsEqualTo(1);
    }

    // ── Settings ───────────────────────────────────────────────────────────────────────────────

    [Test]
    public async Task The_defaults_are_valid_and_allow_a_second_attempt_in_time()
    {
        var o = new ApcoaFlowResilienceOptions();
        await Assert.That(new ApcoaFlowResilienceOptionsValidator().Validate(null, o).Succeeded).IsTrue();
        await Assert.That(o.TotalTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(2 * o.AttemptTimeout + o.MaxRetryDelay).IsLessThanOrEqualTo(o.TotalTimeout);
    }

    [Test]
    public async Task Nonsense_settings_are_refused()
    {
        Action<ApcoaFlowResilienceOptions>[] mistakes =
        [
            o => o.AttemptTimeout = TimeSpan.Zero,
            o => o.TotalTimeout = TimeSpan.FromSeconds(1), // shorter than one attempt
            o => o.TotalTimeout = TimeSpan.FromMinutes(6),
            o => o.MaxRetries = -1,
            o => o.MaxRetries = 6,
            o => o.MaxRetryDelay = TimeSpan.FromSeconds(-1),
            o => o.LoginWait = TimeSpan.FromSeconds(101), // longer than the sign-in may take
            o => o.SecondLoginAfter = TimeSpan.Zero,
            o => o.LoginTimeout = TimeSpan.FromMinutes(6),
        ];
        foreach (var mistake in mistakes)
        {
            var o = new ApcoaFlowResilienceOptions();
            mistake(o);
            await Assert.That(new ApcoaFlowResilienceOptionsValidator().Validate(null, o).Failed).IsTrue();
        }
    }
}
