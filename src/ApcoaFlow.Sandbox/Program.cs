using ApcoaFlow.Sandbox;
using ApcoaFlow.Sandbox.Dumping;
using ApcoaFlow.Sandbox.Scenarios;

// ─────────────────────────────────────────────────────────────────────────────────────────────
// ApcoaFlow.Sandbox — a private, local-only harness for driving the APCOA Flow API with
// FULL request/response dumping, for diagnosis. Not shipped, not a test project.
//
// Usage:
//   dotnet run --project src/ApcoaFlow.Sandbox                  → list scenarios
//   dotnet run --project src/ApcoaFlow.Sandbox -- account         → run a scenario
//
// Every run writes to src/ApcoaFlow.Sandbox/out/<UTC-timestamp>/ : one NNNN_*.http file per HTTP
// exchange (full headers + body, request and response) plus run.log and meta.txt.
//
// SAFETY: starting / extending / stopping sessions can be BILLABLE. Keep casual probing read-only.
// Write only on a parking from FreeTestParkings (src/ApcoaFlowApiClient.Tests/Live/FreeTestParkings.cs; docs/API-NOTES.md
// "Test parkings") right after a dated PLN 0.00 quote for the test car, and only with the user's OK. The one paid
// exception is the postpay-session scenario (SANDBOX_ALLOW_PAID=yes): the user's OK for each run, after the expected
// and worst-case cost.
// ─────────────────────────────────────────────────────────────────────────────────────────────

var scenarioName = args.FirstOrDefault();

if (string.IsNullOrWhiteSpace(scenarioName))
{
    Console.WriteLine("Available scenarios:");
    foreach (var s in ScenarioRegistry.All)
        Console.WriteLine($"  {s.Name,-20} {s.Description}");
    Console.WriteLine();
    Console.WriteLine("Run one with:  dotnet run --project src/ApcoaFlow.Sandbox -- <name>");
    return 0;
}

var scenario = ScenarioRegistry.Find(scenarioName);
if (scenario is null)
{
    Console.Error.WriteLine($"Unknown scenario '{scenarioName}'. Known: {string.Join(", ", ScenarioRegistry.All.Select(s => s.Name))}");
    return 2;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var run = new DumpRun(scenario.Name);
await using var services = SandboxHost.Build(run);

run.Log($"scenario '{scenario.Name}' starting…");
try
{
    await scenario.RunAsync(services, run, cts.Token);
    run.Log($"scenario '{scenario.Name}' finished OK.");
}
catch (Exception ex)
{
    run.Log($"scenario '{scenario.Name}' FAILED: {ex}");
    Console.Error.WriteLine($"\nScenario failed — see the dump for the wire traffic. {ex.Message}");
    Console.WriteLine($"\nDump directory: {run.Directory}");
    return 1;
}

Console.WriteLine($"\nDump directory: {run.Directory}");
return 0;
