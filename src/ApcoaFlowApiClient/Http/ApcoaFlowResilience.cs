using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Timeout;

namespace ApcoaFlowApiClient.Http;

/// <summary>
/// Binds the <c>Resilience</c> section: time limits and retries of one APCOA request, and how long a call waits for a
/// slow sign-in. Measured times behind the defaults: docs/API-NOTES.md, "Timeouts and retries".
/// </summary>
public sealed class ApcoaFlowResilienceOptions
{
    public const string Section = "Resilience";

    /// <summary>
    /// Longest one API request may take: every attempt, the pauses and waiting for the rate limit. Default 10 s. A
    /// sign-in it needs first has its own limit (<see cref="LoginWait"/>).
    /// </summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Time limit of one attempt, response body included. Default 4.5 s (slowest read seen: 3.5 s). Starts and
    /// extensions get the whole <see cref="TotalTimeout"/>: they have only one attempt.
    /// </summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(4.5);

    /// <summary>Extra attempts after a temporary failure; 0 turns retries off. Ending a session: at most one. Default 2.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>Longest pause before a retry (pauses start around 0.25 s and grow, with jitter). Default 0.5 s.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a call waits for a sign-in; the sign-in goes on in the background after that. Default 20 s.</summary>
    public TimeSpan LoginWait { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// A sign-in not answered by then gets a second one next to it, and the first answer counts. Default 30 s; from
    /// <see cref="LoginTimeout"/> on = never.
    /// </summary>
    public TimeSpan SecondLoginAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>When a sign-in is given up. Default 100 s (slowest seen: 71 s).</summary>
    public TimeSpan LoginTimeout { get; set; } = TimeSpan.FromSeconds(100);
}

/// <summary>Sane values only: a typo must not make every call time out or hang.</summary>
public sealed class ApcoaFlowResilienceOptionsValidator : IValidateOptions<ApcoaFlowResilienceOptions>
{
    public ValidateOptionsResult Validate(string? name, ApcoaFlowResilienceOptions options)
    {
        var failures = new List<string>();
        void Between(string setting, TimeSpan value, TimeSpan min, TimeSpan max)
        {
            if (value < min || value > max)
                failures.Add($"Resilience:{setting} must be between {min} and {max} (got {value}).");
        }

        var shortest = TimeSpan.FromMilliseconds(100);
        Between(nameof(options.AttemptTimeout), options.AttemptTimeout, shortest, TimeSpan.FromMinutes(1));
        Between(nameof(options.TotalTimeout), options.TotalTimeout, shortest, TimeSpan.FromMinutes(5));
        if (options.TotalTimeout < options.AttemptTimeout)
            failures.Add($"Resilience:TotalTimeout ({options.TotalTimeout}) must not be shorter than Resilience:AttemptTimeout ({options.AttemptTimeout}).");
        if (options.MaxRetries is < 0 or > 5)
            failures.Add($"Resilience:MaxRetries must be between 0 and 5 (got {options.MaxRetries}).");
        Between(nameof(options.MaxRetryDelay), options.MaxRetryDelay, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        Between(nameof(options.LoginTimeout), options.LoginTimeout, shortest, TimeSpan.FromMinutes(5));
        Between(nameof(options.LoginWait), options.LoginWait, shortest, TimeSpan.FromMinutes(5));
        if (options.LoginWait > options.LoginTimeout)
            failures.Add($"Resilience:LoginWait ({options.LoginWait}) must not be longer than Resilience:LoginTimeout ({options.LoginTimeout}).");
        Between(nameof(options.SecondLoginAfter), options.SecondLoginAfter, shortest, TimeSpan.FromMinutes(5));
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>APCOA didn't answer in time, retries included. For a start, extension or stop: it was never sent.</summary>
public sealed class ApcoaFlowTimeoutException(Exception inner) : HttpRequestException("APCOA did not answer in time.", inner);

/// <summary>
/// A start, extension or stop was sent but its answer never arrived (timeout, dropped connection): APCOA may or may not
/// have done it. Look at the running sessions before anything else; repeating a start could charge twice.
/// </summary>
public sealed class ApcoaFlowUnconfirmedException(Exception inner) : HttpRequestException("APCOA did not confirm the change.", inner);

/// <summary>
/// The HTTP pipelines. API and token refresh: failure translation → total timeout → retry → rate limit → attempt
/// timeout → body buffering → network. Password sign-in: rate limit only; its limits are the token store's.
/// </summary>
internal static class ApcoaFlowResilience
{
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMilliseconds(250);

    // A refresh takes ~0.2 s, and a failed one falls back to a sign-in: no point in waiting long.
    private static readonly TimeSpan RefreshAttemptTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RefreshTotalTimeout = TimeSpan.FromSeconds(5);

    private static readonly HttpRequestOptionsKey<SendState> StateKey = new("apcoa-send-state");

    /// <summary>What repeating a request would do.</summary>
    internal enum RequestKind
    {
        /// <summary>Changes nothing: repeat freely.</summary>
        Read,

        /// <summary>Changes something, but a repeat is harmless (a second stop answers 204 again; a refresh).</summary>
        Repeatable,

        /// <summary>A start or extension: a repeat could charge twice. Never repeated once it may have been sent.</summary>
        Once,
    }

    internal static RequestKind KindOf(HttpRequestMessage? request) => request switch
    {
        { Method.Method: "GET" } => RequestKind.Read,
        { RequestUri.AbsolutePath: var path } when path.Contains("/sessions/stopParking/", StringComparison.Ordinal)
            || path == "/connect/token" => RequestKind.Repeatable,
        _ => RequestKind.Once, // anything new is treated as unsafe to repeat
    };

    /// <summary>Added after the auth handler, so its re-send after a refused token gets its own time and permits.</summary>
    public static void AddApcoaResilience(this IHttpClientBuilder builder, bool isRefresh = false)
    {
        // Bounded below. HttpClient's own 100 s limit would also cover the sign-in inside the auth handler.
        builder.ConfigureHttpClient(c => c.Timeout = Timeout.InfiniteTimeSpan);
        builder.AddHttpMessageHandler(() => new FailureHandler());
        builder.AddResilienceHandler("apcoa", (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<ApcoaFlowResilienceOptions>>().Value;
            var total = isRefresh ? RefreshTotalTimeout : options.TotalTimeout;
            var attempt = isRefresh ? RefreshAttemptTimeout : options.AttemptTimeout;

            pipeline.AddTimeout(total);
            if (options.MaxRetries > 0)
                pipeline.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = options.MaxRetries,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    Delay = FirstRetryDelay,
                    MaxDelay = options.MaxRetryDelay,
                    ShouldRetryAfterHeader = false, // a long Retry-After would break the time limit
                    ShouldHandle = args => ValueTask.FromResult(
                        ShouldRetry(KindOf(args.Context.GetRequestMessage()), args.AttemptNumber, args.Outcome)),
                    OnRetry = args =>
                    {
                        ApcoaTelemetry.Event("apcoa.retrying",
                            ("url.path", args.Context.GetRequestMessage()?.RequestUri?.AbsolutePath),
                            ("reason", args.Outcome.Exception?.GetType().Name ?? $"HTTP {(int)args.Outcome.Result!.StatusCode}"));
                        return default;
                    },
                });
            pipeline.AddRateLimiter(context.ServiceProvider.GetRequiredService<ApcoaFlowRateLimiter>().Limiter);
            pipeline.AddTimeout(new HttpTimeoutStrategyOptions
            {
                TimeoutGenerator = args => ValueTask.FromResult(
                    KindOf(args.Context.GetRequestMessage()) == RequestKind.Once ? total : attempt),
            });
        });
        builder.AddHttpMessageHandler(() => new NetworkEdgeHandler());
    }

    /// <summary>Password sign-in: the shared rate limit, no time limit or retry here (see <see cref="Auth.TokenStore"/>).</summary>
    public static void AddApcoaRateLimitOnly(this IHttpClientBuilder builder)
    {
        builder.ConfigureHttpClient(c => c.Timeout = TimeSpan.FromMinutes(5)); // a backstop: the longest LoginTimeout allowed
        builder.AddResilienceHandler("apcoa-rate-limit", (pipeline, context) =>
            pipeline.AddRateLimiter(context.ServiceProvider.GetRequiredService<ApcoaFlowRateLimiter>().Limiter));
    }

    private static bool ShouldRetry(RequestKind kind, int attempt, Outcome<HttpResponseMessage> outcome)
    {
        if (kind == RequestKind.Repeatable && attempt > 0)
            return false; // one retry
        return outcome switch
        {
            { Exception: HttpRequestException ex } when NeverSent(ex) => true,
            { Exception: HttpRequestException or TimeoutRejectedException } => kind != RequestKind.Once,
            // Not 429 and not 403: asking again within seconds only adds to the problem.
            { Result.StatusCode: >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout } => kind != RequestKind.Once,
            _ => false,
        };
    }

    /// <summary>The connection was never made, so APCOA can't have seen the request.</summary>
    private static bool NeverSent(HttpRequestException ex) => ex.HttpRequestError is
        HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or
        HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError;

    private sealed class SendState
    {
        /// <summary>Some attempt may have reached APCOA (a time-out while still queued for the rate limit hasn't).</summary>
        public volatile bool MayHaveBeenSent;
    }

    /// <summary>
    /// Turns the final failure into an <see cref="HttpRequestException"/> that says what is known, so callers need no
    /// Polly types and a change that may have been made is never reported as a plain failure.
    /// </summary>
    private sealed class FailureHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var state = new SendState(); // fresh: the auth handler's re-send copies the options of the refused request
            request.Options.Set(StateKey, state);
            try
            {
                return await base.SendAsync(request, ct);
            }
            catch (Exception ex) when (ex is TimeoutRejectedException or HttpRequestException &&
                                       KindOf(request) != RequestKind.Read && state.MayHaveBeenSent)
            {
                throw new ApcoaFlowUnconfirmedException(ex);
            }
            catch (TimeoutRejectedException ex)
            {
                throw new ApcoaFlowTimeoutException(ex);
            }
        }
    }

    /// <summary>
    /// Innermost: notes that a request goes out, and reads the whole body inside the attempt, so a stalled body times
    /// out too.
    /// </summary>
    private sealed class NetworkEdgeHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.Options.TryGetValue(StateKey, out var state);
            var sentBefore = state?.MayHaveBeenSent ?? false;
            if (state is not null) state.MayHaveBeenSent = true;

            HttpResponseMessage? response = null;
            try
            {
                response = await base.SendAsync(request, ct);
                await response.Content.LoadIntoBufferAsync(ct);
                return response;
            }
            catch (Exception ex)
            {
                if (state is not null && ex is HttpRequestException http && NeverSent(http))
                    state.MayHaveBeenSent = sentBefore;
                response?.Dispose();
                throw;
            }
        }
    }
}
