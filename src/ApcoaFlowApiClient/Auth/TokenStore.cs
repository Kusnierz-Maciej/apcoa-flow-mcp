using System.Collections.Concurrent;
using ApcoaFlowApiClient.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ApcoaFlowApiClient.Auth;

/// <summary>
/// Per-account access tokens, shared by every request of that account. A fresh token is returned as is; an expiring
/// one is renewed with the refresh token; when that fails (or there is none) the store logs in again with the
/// password grant.
/// </summary>
/// <remarks>
/// A login usually takes 7–8 s but can take over a minute after a long pause (docs/API-NOTES.md, "Sign-in"). So renewals
/// run in the background, one per account: a caller waits at most <see cref="ApcoaFlowResilienceOptions.LoginWait"/> and
/// then gets <see cref="ApcoaFlowSignInPendingException"/>, while the login goes on and the next call finds its token. A
/// login that is still silent after <see cref="ApcoaFlowResilienceOptions.SecondLoginAfter"/> gets a second one next
/// to it (not instead of it: we don't know whether a new one would be faster), and the first answer counts.
/// </remarks>
public sealed class TokenStore(
    TokenClient tokenClient, TimeProvider time, IOptions<ApcoaFlowResilienceOptions> options, ILogger<TokenStore> logger) : IDisposable
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new();
    private readonly CancellationTokenSource _stopping = new();

    private sealed class Entry
    {
        public readonly Lock Lock = new();
        public AccessTokens? Tokens;
        public Task<AccessTokens>? Renewal;
        public Task<TokenGrantOutcome>? Login;
    }

    /// <summary>A valid access token for <paramref name="credentials"/>, renewing or logging in when needed.</summary>
    /// <exception cref="ApcoaFlowCredentialsRejectedException">The password grant rejected the credentials.</exception>
    /// <exception cref="ApcoaFlowAuthUnavailableException">The auth server failed for another reason.</exception>
    /// <exception cref="ApcoaFlowSignInPendingException">The login is slow and still running in the background.</exception>
    public async Task<string> GetAccessTokenAsync(ApcoaFlowCredentials credentials, CancellationToken ct)
    {
        var entry = _entries.GetOrAdd(credentials.CacheKey, _ => new Entry());
        Task<AccessTokens> renewal;
        lock (entry.Lock)
        {
            if (entry.Tokens is { } cached && cached.IsFresh(time.GetUtcNow()))
                return cached.AccessToken;
            if (entry.Renewal is not { IsCompleted: false })
                entry.Renewal = Background(() => RenewAsync(entry, credentials));
            renewal = entry.Renewal;
        }

        // Waiting as long as a login may take = waiting for its outcome (it ends by itself), not racing its time limit.
        var wait = options.Value.LoginWait < options.Value.LoginTimeout ? options.Value.LoginWait : Timeout.InfiniteTimeSpan;
        try
        {
            return (await renewal.WaitAsync(wait, ct)).AccessToken;
        }
        catch (TimeoutException)
        {
            logger.LogWarning("APCOA sign-in hasn't answered within {Wait}; it goes on in the background.", wait);
            throw new ApcoaFlowSignInPendingException();
        }
    }

    /// <summary>
    /// Checks the credentials with a real login, however long it takes (the sign-in page: someone is waiting), and keeps
    /// the token so the first tool call doesn't log in again.
    /// </summary>
    public async Task<TokenGrantOutcome> SignInAsync(ApcoaFlowCredentials credentials, CancellationToken ct)
    {
        var entry = _entries.GetOrAdd(credentials.CacheKey, _ => new Entry());
        var outcome = await SharedLogin(entry, credentials).WaitAsync(ct);
        if (outcome.Kind != TokenGrantOutcomeKind.Ok && entry.Tokens is null)
            _entries.TryRemove(new(credentials.CacheKey, entry)); // don't collect mistyped passwords
        return outcome;
    }

    /// <summary>
    /// Forgets <paramref name="staleAccessToken"/> after the API rejected it, so the next call renews. Does nothing when
    /// another caller already replaced it.
    /// </summary>
    public void Invalidate(ApcoaFlowCredentials credentials, string staleAccessToken)
    {
        if (!_entries.TryGetValue(credentials.CacheKey, out var entry)) return;
        lock (entry.Lock)
        {
            // Keep the refresh token: a rejected access token doesn't mean the refresh token is dead.
            if (entry.Tokens is { } tokens && tokens.AccessToken == staleAccessToken)
                entry.Tokens = tokens with { ExpiresAt = DateTimeOffset.MinValue };
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private async Task<AccessTokens> RenewAsync(Entry entry, ApcoaFlowCredentials credentials)
    {
        AccessTokens? previous;
        lock (entry.Lock) previous = entry.Tokens;
        if (previous?.RefreshToken is { } refreshToken)
        {
            using var refresh = ApcoaTelemetry.Source.StartActivity("apcoa.token_refresh");
            var refreshed = await tokenClient.RefreshGrantAsync(refreshToken, _stopping.Token);
            refresh?.SetTag(ApcoaTelemetry.Tags.Outcome, refreshed.Kind.ToString());
            if (refreshed.Kind == TokenGrantOutcomeKind.Ok)
            {
                lock (entry.Lock) entry.Tokens = refreshed.Tokens;
                return refreshed.Tokens!;
            }
            logger.LogInformation("APCOA token refresh failed ({Detail}); logging in again.", refreshed.Detail);
        }

        var outcome = await SharedLogin(entry, credentials);
        return outcome.Kind switch
        {
            TokenGrantOutcomeKind.Ok => outcome.Tokens!,
            TokenGrantOutcomeKind.Rejected => throw new ApcoaFlowCredentialsRejectedException(outcome.Detail),
            _ => throw new ApcoaFlowAuthUnavailableException(outcome.Detail),
        };
    }

    /// <summary>The account's running login, or a new one. A successful one stores its tokens itself.</summary>
    private Task<TokenGrantOutcome> SharedLogin(Entry entry, ApcoaFlowCredentials credentials)
    {
        lock (entry.Lock)
        {
            if (entry.Login is not { IsCompleted: false })
                entry.Login = Background(async () =>
                {
                    var outcome = await LoginAsync(credentials);
                    if (outcome.Kind == TokenGrantOutcomeKind.Ok)
                        lock (entry.Lock) entry.Tokens = outcome.Tokens;
                    return outcome;
                });
            return entry.Login;
        }
    }

    private async Task<TokenGrantOutcome> LoginAsync(ApcoaFlowCredentials credentials)
    {
        using var login = ApcoaTelemetry.Source.StartActivity("apcoa.login");
        login?.SetTag(ApcoaTelemetry.Tags.UserEmail, credentials.Username);
        var started = time.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        limit.CancelAfter(options.Value.LoginTimeout);

        var first = AttemptAsync();
        var running = new List<Task<TokenGrantOutcome>> { first };
        if (options.Value.SecondLoginAfter < options.Value.LoginTimeout &&
            await Task.WhenAny(first, Task.Delay(options.Value.SecondLoginAfter, limit.Token)) != first &&
            !limit.IsCancellationRequested)
        {
            logger.LogWarning("APCOA login hasn't answered within {Wait}; starting a second one next to it.", options.Value.SecondLoginAfter);
            running.Add(AttemptAsync());
        }
        var attempts = running.Count;

        TokenGrantOutcome outcome;
        Task<TokenGrantOutcome> answered;
        do
        {
            answered = await Task.WhenAny(running);
            outcome = await answered;
            running.Remove(answered);
        } while (outcome.Kind == TokenGrantOutcomeKind.ApiError && running.Count > 0); // the other one may still work
        await limit.CancelAsync(); // a login that lost

        var winner = answered == first ? 1 : 2;
        var seconds = time.GetElapsedTime(started).TotalSeconds;
        login?.SetTag(ApcoaTelemetry.Tags.Outcome, outcome.Kind.ToString());
        login?.SetTag(ApcoaTelemetry.Tags.LoginAttempts, attempts);
        login?.SetTag(ApcoaTelemetry.Tags.LoginAnsweredBy, winner);
        if (outcome.Kind != TokenGrantOutcomeKind.Ok)
            login?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, outcome.Kind.ToString());
        logger.LogInformation("APCOA login: {Outcome} after {Seconds:0.0} s (answered by login {Winner} of {Attempts}).",
            outcome.Kind, seconds, winner, attempts);
        return outcome;

        async Task<TokenGrantOutcome> AttemptAsync()
        {
            try { return await tokenClient.PasswordGrantAsync(credentials, limit.Token); }
            catch (OperationCanceledException) { return TokenGrantOutcome.Api($"password: no answer within {options.Value.LoginTimeout}"); }
        }
    }

    /// <summary>Runs on its own: the callers that wait for it may give up, and nobody may be left to see it fail.</summary>
    private static Task<T> Background<T>(Func<Task<T>> work)
    {
        var task = Task.Run(work);
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }
}
