namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>Central list of runnable scenarios, keyed by <see cref="IScenario.Name"/>.</summary>
public static class ScenarioRegistry
{
    public static readonly IReadOnlyList<IScenario> All =
    [
        new DumpSessionsScenario(),
        new InvestigateCarrefourScenario(),
        new InvestigateAldiScenario(),
        new InvestigateParkingScenario(),
        new FreeTimeCandidatesScenario(),
        new StartFreeAldiScenario(),
        new CaptureCarrefourPaidStartScenario(),
        new DumpTariffScenario(),
        new LoginProbeScenario(),
        new ProbeSilentSuccessesScenario(),
        new ToolsSmokeScenario(),
    ];

    public static IScenario? Find(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
}
