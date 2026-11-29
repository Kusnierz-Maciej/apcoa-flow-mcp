using ApcoaFlow.Sandbox.Dumping;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.ParkingData;
using Microsoft.Extensions.DependencyInjection;

namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>
/// WHAT: READ-ONLY look at any parking, given by id in the <c>SANDBOX_PARKING_ID</c> env var: lot + tariff
/// config, applicable offers (with the nested promotion), promotion/validate, and breakdowns at
/// 30/60/90/120/180/240 min without and with the first offer. Starts / extends / stops NOTHING.
///
/// WHY: 616319 (the live tests' free parking) quoted 5.00 PLN on 2026-11-29, so the tests need new
/// test parkings with free time; this checks a candidate (e.g. a "Centrum Handlowe" found by name).
///
/// Optional <c>SANDBOX_PLATE</c>: look up offers/quotes for another plate (offers are keyed by plate).
///
/// Run: <c>SANDBOX_PARKING_ID=10320 dotnet run --project src/ApcoaFlow.Sandbox -- investigate-parking</c>
/// </summary>
public sealed class InvestigateParkingScenario : IScenario
{
    public string Name => "investigate-parking";
    public string Description => "Read-only: any parking (SANDBOX_PARKING_ID) lots, tariff, offers, validate, and 30–240-min breakdowns.";

    public async Task RunAsync(IServiceProvider services, DumpRun run, CancellationToken ct)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("SANDBOX_PARKING_ID"), out var parkingId))
        {
            run.Log("set SANDBOX_PARKING_ID to the parking id to investigate.");
            return;
        }

        var api = services.GetRequiredService<IApcoaFlowApi>();
        var data = services.GetRequiredService<IApcoaParkingDataSource>();

        var consumer = await api.GetConsumerAsync(ct: ct);
        var plate = Environment.GetEnvironmentVariable("SANDBOX_PLATE") is { Length: > 0 } other
            ? other // offers are looked up by plate: another plate shows what a car that hasn't used them gets
            : consumer.VehicleInformationResponses.FirstOrDefault(v => v.IsDefault == 1)?.VehicleNumber
              ?? consumer.VehicleInformationResponses.First().VehicleNumber;
        run.Log($"consumer id={consumer.Id} plate='{plate}'");

        var entry = await data.GetByIdAsync(parkingId, ct);
        run.Log(entry is null
            ? $"parking {parkingId} not in offline dataset — querying lots directly anyway."
            : $"parking {parkingId} '{entry.DisplayName}' {entry.City} ({entry.Latitude},{entry.Longitude})");

        await InvestigateAldiScenario.InvestigateParkingAsync(
            api, parkingId, entry?.DisplayName ?? "(unknown)", plate, consumer.Id, run, ct,
            [30, 60, 90, 120, 180, 240]);

        run.Log("investigation complete — read the NNNN_*.http files for full request/response bodies.");
    }
}
