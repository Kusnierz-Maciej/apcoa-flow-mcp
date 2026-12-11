using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Models;
using Refit;

namespace ApcoaFlowMcp.Apcoa;

/// <summary>
/// The API client every tool gets (<see cref="CachingApcoaFlowApiRegistration.AddCachingApcoaFlowApiClient"/>): passes
/// each call through and remembers what doesn't change from what passes by — today each parking's time zone
/// (<see cref="ParkingTime"/>) from every details call, search result and map pin, and each parking's name → id
/// (also from running sessions and history details) for the history, whose entries carry only names. The place to
/// add more caching.
/// Registering the plain client in the server is a compile error (BannedSymbols.txt).
/// </summary>
public sealed class CachingApcoaFlowApi(IApcoaFlowApi inner) : IApcoaFlowApi
{
    public async Task<SpaceDetails> GetSpaceAsync(string spaceId, IEnumerable<int>? priceOptions = null, CancellationToken ct = default)
    {
        var details = await inner.GetSpaceAsync(spaceId, priceOptions, ct);
        ParkingTime.Remember(details.Id ?? spaceId, details.Coordinates);
        ParkingTime.RememberName(details.Name, details.Id ?? spaceId);
        return details;
    }

    public async Task<SearchResponse> SearchAsync(SearchQuery query, CancellationToken ct = default)
    {
        var response = await inner.SearchAsync(query, ct);
        foreach (var space in response.Spaces)
        {
            ParkingTime.Remember(space.Id, space.Coordinates);
            ParkingTime.RememberName(space.Name, space.Id);
        }
        return response;
    }

    public async Task<List<MapSpace>> GetSpacesByBoundingBoxAsync(BoundingBoxQuery query, CancellationToken ct = default)
    {
        var pins = await inner.GetSpacesByBoundingBoxAsync(query, ct);
        foreach (var pin in pins)
        {
            ParkingTime.Remember(pin.Id, pin.Coordinates);
            ParkingTime.RememberName(pin.Name, pin.Id);
        }
        return pins;
    }

    // Everything else passes straight through.
    public Task<UserProfile> GetUserProfileAsync(CancellationToken ct = default) => inner.GetUserProfileAsync(ct);
    public Task<List<Vehicle>> GetVehiclesAsync(CancellationToken ct = default) => inner.GetVehiclesAsync(ct);
    public Task<List<PaymentMethod>> GetPaymentMethodsAsync(string? spaceId = null, CancellationToken ct = default) => inner.GetPaymentMethodsAsync(spaceId, ct);
    public Task<PriceQuote> GetPriceAsync(PriceQuery query, CancellationToken ct = default) => inner.GetPriceAsync(query, ct);
    public Task<System.Text.Json.JsonElement> GetLengthOfStayPresetsAsync(string spaceId, string licensePlateId, string? startDate = null, CancellationToken ct = default) =>
        inner.GetLengthOfStayPresetsAsync(spaceId, licensePlateId, startDate, ct);
    public Task<PriceQuote> GetUpdatedPriceAsync(string sessionId, int duration, CancellationToken ct = default) => inner.GetUpdatedPriceAsync(sessionId, duration, ct);
    public Task<List<System.Text.Json.JsonElement>> GetBenefitsAsync(CancellationToken ct = default) => inner.GetBenefitsAsync(ct);
    public async Task<List<Session>> GetSessionsAsync(CancellationToken ct = default)
    {
        var sessions = await inner.GetSessionsAsync(ct);
        foreach (var s in sessions)
            ParkingTime.RememberName(s.Space?.Name, s.Space?.Id);
        return sessions;
    }
    public Task<StartParkingResponse> StartParkingAsync(StartParkingRequest request, string idempotencyKey, CancellationToken ct = default) =>
        inner.StartParkingAsync(request, idempotencyKey, ct);
    public Task<PendingStartStatus> GetPendingStartAsync(string pendingId, CancellationToken ct = default) => inner.GetPendingStartAsync(pendingId, ct);
    public Task<IApiResponse<UpdateParkingDurationResponse>> UpdateParkingDurationAsync(UpdateParkingDurationRequest request, CancellationToken ct = default) =>
        inner.UpdateParkingDurationAsync(request, ct);
    public Task StopParkingAsync(string sessionId, CancellationToken ct = default) => inner.StopParkingAsync(sessionId, ct);
    public Task<List<SessionsHistoryItem>> GetSessionsHistoryAsync(int page = 1, int size = 8, CancellationToken ct = default) => inner.GetSessionsHistoryAsync(page, size, ct);
    public async Task<SessionsHistoryDetails> GetSessionsHistoryDetailsAsync(string sessionId, CancellationToken ct = default)
    {
        var details = await inner.GetSessionsHistoryDetailsAsync(sessionId, ct);
        ParkingTime.RememberName(details.SpaceName, details.SpaceId);
        return details;
    }
}

/// <summary>Registers the API client wrapped in <see cref="CachingApcoaFlowApi"/> — the only way the server registers it.</summary>
public static class CachingApcoaFlowApiRegistration
{
    public static IServiceCollection AddCachingApcoaFlowApiClient(this IServiceCollection services,
        IConfiguration? rateLimit = null, IConfiguration? resilience = null)
    {
#pragma warning disable RS0030 // the one allowed use: the plain client, wrapped right below
        services.AddApcoaFlowApiClient(rateLimit: rateLimit, resilience: resilience);
#pragma warning restore RS0030
        var plain = services.Last(d => d.ServiceType == typeof(IApcoaFlowApi));
        services.Remove(plain);
        services.Add(new ServiceDescriptor(typeof(IApcoaFlowApi),
            sp => new CachingApcoaFlowApi((IApcoaFlowApi)(plain.ImplementationFactory?.Invoke(sp)
                ?? plain.ImplementationInstance
                ?? ActivatorUtilities.CreateInstance(sp, plain.ImplementationType!))),
            plain.Lifetime));
        return services;
    }
}
