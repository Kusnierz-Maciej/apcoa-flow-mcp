using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Auth;
using ApcoaFlowApiClient.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Refit;

namespace ApcoaFlowApiClient;

public static class ServiceCollectionExtensions
{
    /// <summary>Named <see cref="HttpClient"/> for the password grant on <c>/connect/token</c> (no auth handler, same rate limit).</summary>
    public const string AuthClientName = "ApcoaFlowAuth";

    /// <summary>Named <see cref="HttpClient"/> for the refresh grant on <c>/connect/token</c>: short time limits and one retry.</summary>
    public const string RefreshClientName = "ApcoaFlowRefresh";

    /// <summary>
    /// Registers <see cref="IApcoaFlowApi"/> with the auth handler, the token client/store, the sign-in validator and
    /// the shared rate limit. The caller registers an <see cref="IApcoaFlowCredentialProvider"/>.
    /// </summary>
    /// <param name="configureClient">
    /// Appends handlers to every pipeline (API and auth server), innermost, so e.g. the sandbox's dump handler sees each
    /// physical send, including logins, refreshes and every retry.
    /// </param>
    /// <param name="rateLimit">The <c>RateLimit</c> section; defaults apply when null.</param>
    /// <param name="resilience">The <c>Resilience</c> section (time limits, retries); defaults apply when null.</param>
    public static IServiceCollection AddApcoaFlowApiClient(
        this IServiceCollection services,
        Action<IHttpClientBuilder>? configureClient = null,
        IConfiguration? rateLimit = null,
        IConfiguration? resilience = null)
    {
        var rateLimitOptions = services.AddOptions<ApcoaFlowRateLimitOptions>();
        if (rateLimit is not null)
            rateLimitOptions.Bind(rateLimit);
        rateLimitOptions.ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ApcoaFlowRateLimitOptions>, ApcoaFlowRateLimitOptionsValidator>());

        var resilienceOptions = services.AddOptions<ApcoaFlowResilienceOptions>();
        if (resilience is not null)
            resilienceOptions.Bind(resilience);
        resilienceOptions.ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ApcoaFlowResilienceOptions>, ApcoaFlowResilienceOptionsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ApcoaFlowRateLimiter>();
        services.TryAddSingleton<TokenClient>();
        services.TryAddSingleton<TokenStore>();
        services.TryAddTransient<IApcoaFlowLoginValidator, ApcoaFlowLoginValidator>();
        services.AddTransient<ApcoaFlowAuthHandler>();

        var api = services
            .AddRefitClient<IApcoaFlowApi>()
            .ConfigureHttpClient(c => c.BaseAddress = new Uri(ApcoaFlowEndpoints.ApiBaseUrl))
            .AddHttpMessageHandler<ApcoaFlowAuthHandler>();
        // Inside the auth handler: each send takes a rate-limit permit, and a sign-in doesn't use up the request's time.
        api.AddApcoaResilience();
        configureClient?.Invoke(api);

        // The password grant can take over a minute: its time limits are the token store's.
        var auth = services.AddHttpClient(AuthClientName, c => c.BaseAddress = new Uri(ApcoaFlowEndpoints.AuthBaseUrl));
        auth.AddApcoaRateLimitOnly();
        configureClient?.Invoke(auth);

        var refresh = services.AddHttpClient(RefreshClientName, c => c.BaseAddress = new Uri(ApcoaFlowEndpoints.AuthBaseUrl));
        refresh.AddApcoaResilience(isRefresh: true);
        configureClient?.Invoke(refresh);

        return services;
    }
}
