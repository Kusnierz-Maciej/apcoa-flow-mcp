using ApcoaFlowMcp.Security.OAuth;
using Microsoft.Extensions.Options;

namespace ApcoaFlowMcp.Tests;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Redirect URI rules and the single-use record of codes and refresh tokens. No HTTP.</summary>
public class OAuthStoreTests
{
    [Test]
    [Arguments("http://localhost:3118/callback", true)]
    [Arguments("http://localhost/callback", true)]
    [Arguments("http://127.0.0.1:6274/oauth/callback", true)]
    [Arguments("http://[::1]:5000/cb", true)]
    [Arguments("https://claude.ai/api/mcp/auth_callback", true)]
    [Arguments("https://other.example/cb?x=1", true)]
    [Arguments("https://claude.ai@evil.example/cb", false)]
    [Arguments("https://@evil.example/cb", false)]
    [Arguments("https://claude.ai\\@evil.example/cb", false)]
    [Arguments("https://cl\u0430ude.ai/cb", false)]
    [Arguments("https:evil.example", false)]
    [Arguments("https://", false)]
    [Arguments("someapp://callback", false)]
    [Arguments("data:text/html,x", false)]
    [Arguments("http://claude.ai/api/mcp/auth_callback", false)]
    [Arguments("http://localhost.evil.example/cb", false)]
    [Arguments("http://127.0.0.1.evil.example/cb", false)]
    [Arguments("http://localhost@evil.example/cb", false)]
    [Arguments("http://evil.example\\@localhost/cb", false)]
    [Arguments("http://localhost/cb#frag", false)]
    [Arguments("http://localhost/cb\n", false)]
    [Arguments(" http://localhost/cb", false)]
    [Arguments("javascript:alert(1)", false)]
    [Arguments("//localhost/cb", false)]
    [Arguments("", false)]
    [Arguments(null, false)]
    public async Task RedirectPolicy(string? uri, bool allowed)
    {
        await Assert.That(RedirectUriPolicy.IsAllowed(uri)).IsEqualTo(allowed);
    }

    private static TokenFamilyStore Store(ManualTime time, TimeSpan? grace = null) => new(
        Options.Create(new OAuthOptions { RefreshTokenReuseGrace = grace ?? TimeSpan.FromSeconds(30) }), time);

    [Test]
    public async Task Rotate_CountsUp_AndGraceIsCountedFromTheFirstUse()
    {
        var time = new ManualTime();
        var store = Store(time);

        await Assert.That(store.TryRotate("f", 0)).IsEqualTo(1L);
        time.Now += TimeSpan.FromSeconds(20);
        await Assert.That(store.TryRotate("f", 0)).IsEqualTo(1L);   // retry gets the same generation
        time.Now += TimeSpan.FromSeconds(20);
        await Assert.That(store.TryRotate("f", 0)).IsNull();        // a retry doesn't extend the grace
        await Assert.That(store.IsRevoked("f")).IsTrue();
        await Assert.That(store.TryRotate("f", 1)).IsNull();
    }

    [Test]
    public async Task ZeroGrace_IsStrictSingleUse()
    {
        var store = Store(new ManualTime(), TimeSpan.Zero);
        await Assert.That(store.TryRotate("f", 0)).IsEqualTo(1L);
        await Assert.That(store.TryRotate("f", 0)).IsNull();
    }

    [Test]
    public async Task TwoGenerationsBack_IsReuse_EvenWithinGrace()
    {
        var store = Store(new ManualTime());
        store.TryRotate("f", 0);
        store.TryRotate("f", 1);
        await Assert.That(store.TryRotate("f", 0)).IsNull();
        await Assert.That(store.IsRevoked("f")).IsTrue();
    }

    [Test]
    public async Task ParallelUse_NeverForksTheGeneration()
    {
        var store = Store(new ManualTime());
        var results = new System.Collections.Concurrent.ConcurrentBag<long?>();
        Parallel.For(0, 50, _ => results.Add(store.TryRotate("f", 0)));
        await Assert.That(results.All(r => r == 1L)).IsTrue();
    }

    [Test]
    public async Task Code_IsSingleUse_PerFamily()
    {
        var store = Store(new ManualTime());
        await Assert.That(store.TryUseCode("a")).IsTrue();
        await Assert.That(store.TryUseCode("b")).IsTrue();
        await Assert.That(store.TryUseCode("a")).IsFalse();
        await Assert.That(store.IsRevoked("a")).IsTrue();
        await Assert.That(store.IsRevoked("b")).IsFalse();
        await Assert.That(store.IsRevoked(null)).IsFalse();
    }

    [Test]
    public async Task RevokedFamily_IsKeptForTheRefreshLifetime_ThenForgotten()
    {
        var time = new ManualTime();
        var store = Store(time);
        store.TryUseCode("a");
        store.TryUseCode("a");

        time.Now += TimeSpan.FromDays(365);
        store.TryUseCode("x");   // prunes
        await Assert.That(store.IsRevoked("a")).IsTrue();
        time.Now += TimeSpan.FromMinutes(11);
        store.TryUseCode("y");
        await Assert.That(store.IsRevoked("a")).IsFalse();
    }
}
