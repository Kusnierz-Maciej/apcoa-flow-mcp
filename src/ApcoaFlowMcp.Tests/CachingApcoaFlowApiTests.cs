using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Auth;
using ApcoaFlowApiClient.Models;
using ApcoaFlowMcp.Apcoa;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace ApcoaFlowMcp.Tests;

public class CachingApcoaFlowApiTests
{
    [Test]
    public async Task The_server_registration_hands_out_the_caching_decorator()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IApcoaFlowCredentialProvider>());
        services.AddCachingApcoaFlowApiClient();
        using var provider = services.BuildServiceProvider();

        await Assert.That(provider.GetRequiredService<IApcoaFlowApi>()).IsTypeOf<CachingApcoaFlowApi>();
        await Assert.That(services.Count(d => d.ServiceType == typeof(IApcoaFlowApi))).IsEqualTo(1);
    }

    [Test]
    public async Task Every_parking_seen_has_its_time_zone_remembered()
    {
        var fake = FakeApi.Create();
        fake.GetSpacesByBoundingBoxAsync(Arg.Any<BoundingBoxQuery>(), Arg.Any<CancellationToken>())
            .Returns([new MapSpace { Id = "oslo-pin", Name = "Oslo S", Coordinates = new Coordinates(59.911, 10.753) }]);
        fake.GetSpaceAsync("rome", Arg.Any<IEnumerable<int>?>(), Arg.Any<CancellationToken>())
            .Returns(new SpaceDetails { Id = "rome", Name = "Roma", Coordinates = new Coordinates(41.9, 12.5) });
        var api = new CachingApcoaFlowApi(fake);

        await api.GetSpacesByBoundingBoxAsync(new BoundingBoxQuery());
        await api.GetSpaceAsync("rome");

        await Assert.That(ParkingTime.Of("oslo-pin").Id).IsEqualTo("Europe/Oslo");
        await Assert.That(ParkingTime.Of("rome").Id).IsEqualTo("Europe/Rome");
    }
}
