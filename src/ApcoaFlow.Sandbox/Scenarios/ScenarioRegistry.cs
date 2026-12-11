namespace ApcoaFlow.Sandbox.Scenarios;

/// <summary>Central list of runnable scenarios, keyed by <see cref="IScenario.Name"/>.</summary>
public static class ScenarioRegistry
{
    public static readonly IReadOnlyList<IScenario> All =
    [
        new LoginScenario(),
        new AccountScenario(),
        new FindParkingsScenario(),
        new QuotesScenario(),
        new ExpiredTokenScenario(),
        new PaidCandidatesScenario(),
        new FreeCandidatesScenario(),
        new FreeTimeCandidatesScenario(),
        new InvestigateParkingScenario(),
        new ParkingPricingScenario(),
        new DayMaxScenario(),
        new CountriesScenario(),
        new TimingsScenario(),
        new PostPaySessionScenario(),
    ];

    public static IScenario? Find(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
}
