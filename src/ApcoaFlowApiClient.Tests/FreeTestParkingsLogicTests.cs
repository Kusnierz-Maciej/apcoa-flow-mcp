using ApcoaFlowApiClient.Tests.Live;

namespace ApcoaFlowApiClient.Tests;

/// <summary>How the live tests pick a saved free test parking (no network).</summary>
public class FreeTestParkingsLogicTests
{
    private static readonly FreeTestParkings.Saved[] Saved =
    [
        new("long", "Parking A", 180),
        new("short", "Parking B", 60),
        new("mid", "Parking C", 90),
    ];

    [Test]
    public async Task Candidates_are_the_ones_that_cover_the_time_shortest_first()
    {
        var picked = FreeTestParkings.Candidates(Saved, freeFor: 90, isUsedUp: _ => false).Select(s => s.Id);

        await Assert.That(picked).IsEquivalentTo(new[] { "mid", "long" }, TUnit.Assertions.Enums.CollectionOrdering.Matching)
            .Because("the long free windows stay for the tests that need them");
    }

    [Test]
    public async Task Used_up_parkings_are_skipped()
    {
        var picked = FreeTestParkings.Candidates(Saved, freeFor: 30, isUsedUp: id => id == "short").Select(s => s.Id);

        await Assert.That(picked).IsEquivalentTo(new[] { "mid", "long" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }
}
