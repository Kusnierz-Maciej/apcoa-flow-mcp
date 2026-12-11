using System.Text;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Auth;
using ApcoaFlowApiClient.Http;
using ApcoaFlowApiClient.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ApcoaFlowApiClient.Tests.Live;

/// <summary>
/// Shared setup and housekeeping for live tests against the real APCOA Flow API with the test account (user-secrets id
/// <c>apcoa-flow-api-tests</c>, or env <c>ApcoaFlow__Email</c> / <c>ApcoaFlow__Password</c>). Every
/// <c>[Category("LiveApi")]</c> class carries <c>[NotInParallel(LiveApi.Serial)]</c> (one account, one rate limit,
/// one active session per plate), calls <see cref="SweepOnceAtStartAsync"/> (preflight + sweep) from <c>[Before(HookType.Class)]</c> and
/// <see cref="EndActiveSessionsAsync"/> from <c>[After(HookType.Class)]</c>.
/// </summary>
internal static class LiveApi
{
    public const string Serial = "LiveApi";

    private static readonly Lazy<(ServiceProvider Services, ApcoaFlowCredentials Credentials)> Instance = new(Build);

    public static IServiceProvider Services => Instance.Value.Services;
    public static IApcoaFlowApi Api => Services.GetRequiredService<IApcoaFlowApi>();
    public static ApcoaFlowCredentials Credentials => Instance.Value.Credentials;

    /// <summary>
    /// The car live tests use: the first registered car, whatever it is. Never hard-code a car id, plate or name.
    /// Each test reads the vehicles itself (no caching: tests must not depend on each other). Fails without a car.
    /// </summary>
    public static Vehicle FirstRegisteredCar(IReadOnlyList<Vehicle> vehicles)
    {
        var car = vehicles.FirstOrDefault();
        if (car is null)
            Assert.Fail("The test account has no registered car; add one in the APCOA Flow app.");
        return car!;
    }

    /// <summary>
    /// The test account's second car: the first one that isn't the default. The account needs two cars (docs/DEVELOPMENT.md, "Live
    /// tests"): free time is per car and the price rows are the default car's prices, which only a second car can show.
    /// Fails without one.
    /// </summary>
    public static Vehicle SecondCar(IReadOnlyList<Vehicle> vehicles)
    {
        var car = vehicles.FirstOrDefault(v => !v.IsDefault);
        if (car is null || vehicles.Count(v => v.IsDefault) != 1)
            Assert.Fail("The test account needs two cars, one of them the default; add a second car in the APCOA Flow app.");
        return car!;
    }

    /// <summary>The account's default car (<c>isDefault</c>); fails when there isn't exactly one.</summary>
    public static Vehicle DefaultCar(IReadOnlyList<Vehicle> vehicles)
    {
        var defaults = vehicles.Where(v => v.IsDefault).ToList();
        if (defaults.Count != 1)
            Assert.Fail($"The test account must have exactly one default car (has {defaults.Count}); the API sets it when a car is added (the app can't change it later).");
        return defaults[0];
    }

    /// <summary>
    /// The example query for parkings that come with free time (a shop's free 1–1.5 h, once per 4 h per parking), for
    /// the search contract. Sessions start only on a <see cref="FreeTestParkings"/> parking.
    /// </summary>
    public const string FreeTimeQuery = "Biedronka";

    /// <summary>A dated quote for the vehicle, starting now.</summary>
    public static async Task<Money> QuoteAsync(IApcoaFlowApi api, string spaceId, string vehicleId, int minutes) =>
        (await api.GetPriceAsync(new PriceQuery
        {
            SpaceId = spaceId, LicensePlateId = vehicleId, Duration = minutes * 60,
            StartDate = UtcMillisecondsConverter.ToWire(DateTimeOffset.UtcNow),
        })).Total;

    /// <summary>
    /// A warning that shows in the run details even when the test passes: a line in the <c>LIVE_API_WARNINGS</c>
    /// file (the nightly workflow turns each line into a GitHub annotation after the run), a line in the job summary
    /// (<c>$GITHUB_STEP_SUMMARY</c>) and a line on stderr. Both files only when their variable is set, best effort.
    /// </summary>
    /// <remarks>
    /// TUnit keeps a passing test's console output to itself, so a <c>::warning</c> line printed here never reaches
    /// the GitHub log, and the stderr line shows only when the test fails or with <c>--output Detailed</c>. Files are
    /// written directly, so they are not affected.
    /// </remarks>
    public static void Warn(string message)
    {
        var oneLine = message.ReplaceLineEndings(" ");
        Console.Error.WriteLine($"[live] WARNING: {oneLine}");
        AppendBestEffort(Environment.GetEnvironmentVariable("LIVE_API_WARNINGS"), oneLine);
        AppendBestEffort(Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY"), $"- ⚠️ {oneLine}");
    }

    // No BOM: these files are read line by line (annotations) or rendered as Markdown (the job summary).
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static void AppendBestEffort(string? path, string line)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.AppendAllText(path, line + Environment.NewLine, Utf8NoBom); }
        catch (IOException) { /* best effort: never fail a test over its warning */ }
    }

    private static readonly Lazy<Task> StartSweep = new(() => EndActiveSessionsAsync("start-of-run"));

    /// <summary>
    /// Every live class's <c>[Before(HookType.Class)]</c>: first the preflight (the credentials are set, no API call:
    /// without them every class fails at once with the reason, so the whole run ends in seconds instead of each test
    /// failing its own way), then once per run the sweep that ends sessions a crashed previous run left running (they
    /// can bill). Not TUnit's <c>--fail-fast</c>: that would also stop the nightly run at the first broken contract.
    /// </summary>
    public static Task SweepOnceAtStartAsync()
    {
        var (email, password) = ConfiguredCredentials();
        if (email is null || password is null)
            throw new InvalidOperationException(
                $"Live tests need the test account's {(email is null ? "e-mail" : "password")}: {CredentialsHelp}.");
        return StartSweep.Value;
    }

    /// <summary>Stops every running session on the test account. Best effort: logs, never throws.</summary>
    public static async Task EndActiveSessionsAsync(string phase)
    {
        try
        {
            foreach (var s in await Api.GetSessionsAsync())
            {
                try
                {
                    await Api.StopParkingAsync(s.Id);
                    Console.Error.WriteLine($"[live] {phase}: ended lingering session {s.Id} at {s.Space?.Name}");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[live] {phase}: FAILED to end session {s.Id}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[live] {phase}: could not sweep running sessions: {ex.Message}");
        }
    }

    private sealed class Marker;

    /// <summary>Where the test account's credentials come from, for error messages (never the values).</summary>
    public const string CredentialsHelp =
        "set ApcoaFlow:Email and ApcoaFlow:Password in user-secrets (id apcoa-flow-api-tests: dotnet user-secrets set " +
        "--project src/ApcoaFlowApiClient.Tests \"ApcoaFlow:Email\" …), or the env vars ApcoaFlow__Email / ApcoaFlow__Password " +
        "(CI: the repository secrets TEST_APCOAFLOW_EMAIL / TEST_APCOAFLOW_PASSWORD)";

    /// <summary>
    /// The configured e-mail and password, null when missing or blank (an unset GitHub secret arrives as an empty
    /// string, which would otherwise fail later as a refused sign-in). Read fresh each call; values are never logged.
    /// </summary>
    public static (string? Email, string? Password) ConfiguredCredentials()
    {
        var config = new ConfigurationBuilder().AddUserSecrets<Marker>(optional: true).AddEnvironmentVariables().Build();
        static string? Value(string? v) => string.IsNullOrWhiteSpace(v) ? null : v;
        return (Value(config["ApcoaFlow:Email"]), Value(config["ApcoaFlow:Password"]));
    }

    private static (ServiceProvider, ApcoaFlowCredentials) Build()
    {
        var (email, password) = ConfiguredCredentials();
        var credentials = new ApcoaFlowCredentials(
            email ?? throw new InvalidOperationException($"ApcoaFlow:Email is not configured: {CredentialsHelp}."),
            password ?? throw new InvalidOperationException($"ApcoaFlow:Password is not configured: {CredentialsHelp}."));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IApcoaFlowCredentialProvider>(new Static(credentials));
        services.AddApcoaFlowApiClient();
        // The day's first sign-in can take over a minute: wait for it instead of failing like a tool call would.
        services.Configure<ApcoaFlowResilienceOptions>(o => o.LoginWait = o.LoginTimeout);
        return (services.BuildServiceProvider(), credentials);
    }

    private sealed class Static(ApcoaFlowCredentials c) : IApcoaFlowCredentialProvider
    {
        public ApcoaFlowCredentials GetCredentials() => c;
    }
}
