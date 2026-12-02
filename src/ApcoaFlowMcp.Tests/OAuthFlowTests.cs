using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace ApcoaFlowMcp.Tests;

/// <summary>
/// The whole OAuth 2.1 flow against the real HTTP host running in memory (no process, no ports, no account):
/// metadata → dynamic registration → sign-in form → code + PKCE → token → Bearer /mcp tool call → refresh
/// rotation → key revocation. The APCOA login validator and API are mocked and hosted services are removed (no
/// background work in tests); the real login is pinned by the live contract tests (AccountContractTests).
/// </summary>
public class OAuthFlowTests
{
    private const string Secret = "test-token-secret-at-least-32-chars-long";
    private const string Email = "user@example.com";
    private const string Password = "correct-password";
    private const string Redirect = "http://localhost:9/callback";

    private static WebApplicationFactory<Program> Server(string apiKey = "key-a", bool requireKey = true,
        string? accessLifetime = null, TimeProvider? time = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseSetting("Security:AllowedApiKeys:0", apiKey);
            web.UseSetting("Security:TokenSecret", Secret);
            web.UseSetting("Security:RequireMcpApiKey", requireKey.ToString());
            if (accessLifetime is not null) web.UseSetting("OAuth:AccessTokenLifetime", accessLifetime);
            web.ConfigureTestServices(services =>
            {
                if (time is not null) services.AddSingleton(time);
                var validator = Substitute.For<IApcoaFlowLoginValidator>();
                validator.ValidateAsync(Arg.Any<ApcoaFlowCredentials>(), Arg.Any<CancellationToken>())
                    .Returns(ci => ci.ArgAt<ApcoaFlowCredentials>(0) == new ApcoaFlowCredentials(Email, Password)
                        ? TokenGrantOutcome.Success(new AccessTokens("apcoa-token", "refresh", DateTimeOffset.UtcNow.AddHours(1)))
                        : TokenGrantOutcome.Rejected("invalid_grant"));
                services.AddTransient(_ => validator);

                services.AddTransient(_ => FakeApi.Create());
                services.RemoveAll<IHostedService>();
            });
        });

    private static HttpClient Client(WebApplicationFactory<Program> server) =>
        server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static (string Verifier, string Challenge) NewPkce()
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (verifier, challenge);
    }

    private static Task<HttpResponseMessage> PostForm(HttpClient http, string path, Dictionary<string, string> form) =>
        http.PostAsync(path, new FormUrlEncodedContent(form));

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    /// <summary>Signs in through the form and returns the authorization code (asserting the redirect).</summary>
    private static async Task<string> SignInAsync(HttpClient http, string challenge, string? apiKey = "key-a")
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = "mcp-test", ["redirect_uri"] = Redirect, ["state"] = "xyz", ["code_challenge"] = challenge,
            ["apcoa_email"] = Email, ["apcoa_password"] = Password,
        };
        if (apiKey is not null) form["api_key"] = apiKey;

        var response = await PostForm(http, "/authorize", form);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        var location = response.Headers.Location!.ToString();
        await Assert.That(location).StartsWith(Redirect + "?code=");
        await Assert.That(location).EndsWith("&state=xyz");
        return Uri.UnescapeDataString(Regex.Match(location, "code=([^&]+)").Groups[1].Value);
    }

    private static Task<HttpResponseMessage> ExchangeAsync(HttpClient http, string code, string verifier) =>
        PostForm(http, "/token", new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = Redirect,
        });

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient http, string refreshToken) =>
        PostForm(http, "/token", new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken });

    /// <summary>initialize + tools/call over Streamable HTTP with a Bearer token; returns the tool's text.</summary>
    private static async Task<string> CallGetVehiclesAsync(HttpClient http, string accessToken)
    {
        async Task<HttpResponseMessage> Rpc(string json)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            return await http.SendAsync(request);
        }

        var init = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        await Assert.That(init.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var call = await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_vehicles","arguments":{}}}""");
        await Assert.That(call.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var body = await call.Content.ReadAsStringAsync();
        var data = body.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l[5..].Trim()).LastOrDefault() ?? body;
        var result = JsonDocument.Parse(data).RootElement.GetProperty("result");
        await Assert.That(result.TryGetProperty("isError", out var isError) && isError.GetBoolean()).IsFalse();
        return result.GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    [Test]
    public async Task FullFlow_SignIn_Token_ToolCall_Refresh()
    {
        await using var server = Server();
        var http = Client(server);

        // Discovery + dynamic client registration.
        var meta = await Json(await http.GetAsync("/.well-known/oauth-authorization-server"));
        await Assert.That(meta.GetProperty("code_challenge_methods_supported")[0].GetString()).IsEqualTo("S256");
        var registration = await http.PostAsync("/register",
            new StringContent($$"""{"redirect_uris":["{{Redirect}}"]}""", Encoding.UTF8, "application/json"));
        await Assert.That(registration.StatusCode).IsEqualTo(HttpStatusCode.Created);

        // A bare /mcp call is challenged towards the metadata.
        var bare = await http.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
        await Assert.That(bare.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(bare.Headers.WwwAuthenticate.ToString()).Contains("resource_metadata=");

        // Sign-in form renders; wrong password is refused on the form.
        var (verifier, challenge) = NewPkce();
        var form = await http.GetAsync($"/authorize?response_type=code&client_id=mcp-test&redirect_uri={Uri.EscapeDataString(Redirect)}&state=xyz&code_challenge={challenge}&code_challenge_method=S256");
        await Assert.That(await form.Content.ReadAsStringAsync()).Contains("Connect APCOA Flow (unofficial)");
        var wrong = await PostForm(http, "/authorize", new()
        {
            ["redirect_uri"] = Redirect, ["code_challenge"] = challenge, ["api_key"] = "key-a",
            ["apcoa_email"] = Email, ["apcoa_password"] = "nope",
        });
        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        // Correct sign-in → code; a wrong PKCE verifier is rejected; the right one gets tokens.
        var code = await SignInAsync(http, challenge);
        await Assert.That((await ExchangeAsync(http, code, verifier + "x")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        var tokens = await Json(await ExchangeAsync(http, code, verifier));
        var access = tokens.GetProperty("access_token").GetString()!;
        var refresh = tokens.GetProperty("refresh_token").GetString()!;
        await Assert.That(tokens.GetProperty("expires_in").GetInt32()).IsEqualTo(3600);

        // The access token works on /mcp end to end.
        await Assert.That(await CallGetVehiclesAsync(http, access)).IsEqualTo($"{FakeApi.LicensePlate} [default] - {FakeApi.VehicleDescription}");

        // Refresh rotates; an access token can't be used as a refresh token.
        var refreshed = await RefreshAsync(http, refresh);
        await Assert.That(refreshed.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var newAccess = (await Json(refreshed)).GetProperty("access_token").GetString()!;
        await Assert.That(newAccess).IsNotEqualTo(access);
        await Assert.That((await RefreshAsync(http, access)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await CallGetVehiclesAsync(http, newAccess)).Contains(FakeApi.LicensePlate);
    }

    private const string WrongPassword = "wrong <&\" pass";

    /// <summary>The page script's background submit: same form fields, Accept: application/json.</summary>
    private static Task<HttpResponseMessage> PostFormAsJson(HttpClient http, Dictionary<string, string> form)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/authorize") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.ParseAdd("application/json");
        return http.SendAsync(request);
    }

    private static Dictionary<string, string> SignInForm(string challenge, string password) => new()
    {
        ["client_id"] = "mcp-test", ["redirect_uri"] = Redirect, ["state"] = "xyz", ["code_challenge"] = challenge,
        ["api_key"] = "key-a", ["apcoa_email"] = Email, ["apcoa_password"] = password,
    };

    [Test]
    public async Task BackgroundSignIn_Failure_IsJsonError_AndEchoesNothing()
    {
        await using var server = Server();
        var (_, challenge) = NewPkce();

        var wrong = await PostFormAsJson(Client(server), SignInForm(challenge, WrongPassword));
        var body = await wrong.Content.ReadAsStringAsync();

        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(wrong.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
        var json = JsonDocument.Parse(body).RootElement;
        await Assert.That(json.GetProperty("error").GetString()!).Contains("APCOA rejected these credentials");
        await Assert.That(json.GetProperty("field").GetString()).IsEqualTo("credentials");
        await Assert.That(body).DoesNotContain("wrong");
        await Assert.That(body).DoesNotContain("key-a");
        await Assert.That(body).DoesNotContain(Email);
    }

    [Test]
    public async Task BackgroundSignIn_WrongApiKey_PointsAtTheApiKeyField()
    {
        await using var server = Server();
        var (_, challenge) = NewPkce();
        var form = SignInForm(challenge, Password);
        form["api_key"] = "not-a-key";

        var response = await PostFormAsJson(Client(server), form);
        var json = await Json(response);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(json.GetProperty("field").GetString()).IsEqualTo("api_key");
        await Assert.That(json.GetProperty("error").GetString()!).Contains("API key");
    }

    [Test]
    public async Task BackgroundSignIn_Success_ReturnsRedirectUrl_WithWorkingCode()
    {
        await using var server = Server();
        var http = Client(server);
        var (verifier, challenge) = NewPkce();

        var ok = await PostFormAsJson(http, SignInForm(challenge, Password));
        await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.OK);   // not a 302: fetch would follow it itself
        var redirect = (await Json(ok)).GetProperty("redirect").GetString()!;

        await Assert.That(redirect).StartsWith(Redirect + "?code=");
        await Assert.That(redirect).EndsWith("&state=xyz");
        var code = Uri.UnescapeDataString(Regex.Match(redirect, "code=([^&]+)").Groups[1].Value);
        await Assert.That((await ExchangeAsync(http, code, verifier)).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task NoScriptSignIn_Failure_ReRendersForm_KeepingOnlyTheEmail_NotCached()
    {
        await using var server = Server();
        var (_, challenge) = NewPkce();

        var wrong = await PostForm(Client(server), "/authorize", SignInForm(challenge, WrongPassword));
        var html = await wrong.Content.ReadAsStringAsync();

        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(html).Contains("APCOA rejected these credentials");
        await Assert.That(html).Contains($"value=\"{Email}\"");
        await Assert.That(html).DoesNotContain("wrong &lt;&amp;&quot; pass");
        await Assert.That(html).DoesNotContain("value=\"key-a\"");
        await Assert.That(wrong.Headers.CacheControl?.NoStore).IsTrue();
    }

    [Test]
    public async Task RemovingTheApiKey_RevokesItsTokens()
    {
        string access, refresh;
        await using (var before = Server(apiKey: "key-a"))
        {
            var http = Client(before);
            var (verifier, challenge) = NewPkce();
            var tokens = await Json(await ExchangeAsync(http, await SignInAsync(http, challenge), verifier));
            access = tokens.GetProperty("access_token").GetString()!;
            refresh = tokens.GetProperty("refresh_token").GetString()!;
        }

        // "Restart" with key-a removed (same token secret): both tokens are dead.
        await using var after = Server(apiKey: "key-b");
        var client = Client(after);
        await Assert.That((await RefreshAsync(client, refresh)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        await Assert.That((await client.SendAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task WithoutApiKeyRequirement_FormHasNoKeyField_AndSignInWorks()
    {
        await using var server = Server(requireKey: false);
        var http = Client(server);
        var (verifier, challenge) = NewPkce();

        var form = await http.GetAsync($"/authorize?response_type=code&client_id=x&redirect_uri={Uri.EscapeDataString(Redirect)}&code_challenge={challenge}&code_challenge_method=S256");
        await Assert.That(await form.Content.ReadAsStringAsync()).DoesNotContain("name=\"api_key\"");

        var tokens = await ExchangeAsync(http, await SignInAsync(http, challenge, apiKey: null), verifier);
        await Assert.That(tokens.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task AccessTokenLifetime_Setting_IsUsed()
    {
        await using var server = Server(accessLifetime: "00:00:30");
        var http = Client(server);
        var (verifier, challenge) = NewPkce();

        var tokens = await Json(await ExchangeAsync(http, await SignInAsync(http, challenge), verifier));

        await Assert.That(tokens.GetProperty("expires_in").GetInt32()).IsEqualTo(30);
    }

    private const string ClaudeCallback = "https://claude.ai/api/mcp/auth_callback";

    private static string AuthorizeUrl(string redirect, string challenge) =>
        $"/authorize?response_type=code&client_id=x&redirect_uri={Uri.EscapeDataString(redirect)}&code_challenge={challenge}&code_challenge_method=S256";

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient http, string json) =>
        http.PostAsync("/register", new StringContent(json, Encoding.UTF8, "application/json"));

    [Test]
    [Arguments("http://evil.example/cb")]
    [Arguments("javascript:alert(1)//")]
    [Arguments("https://claude.ai@evil.example/cb")]
    [Arguments("http://localhost@evil.example/cb")]
    public async Task UnsafeRedirectUri_IsRefused_AtRegister_Form_AndSubmit(string redirect)
    {
        await using var server = Server();
        var http = Client(server);
        var (_, challenge) = NewPkce();

        var registration = await RegisterAsync(http, JsonSerializer.Serialize(new { redirect_uris = new[] { redirect } }));
        await Assert.That(registration.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await Json(registration)).GetProperty("error").GetString()).IsEqualTo("invalid_redirect_uri");

        var page = await http.GetAsync(AuthorizeUrl(redirect, challenge));
        await Assert.That(page.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await page.Content.ReadAsStringAsync()).DoesNotContain("<form");

        // Correct credentials must not yield a code either, on both submit paths.
        var form = SignInForm(challenge, Password);
        form["redirect_uri"] = redirect;
        var plain = await PostForm(http, "/authorize", form);
        await Assert.That(plain.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(plain.Headers.Location).IsNull();
        var background = await PostFormAsJson(http, form);
        await Assert.That(background.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await Json(background)).TryGetProperty("redirect", out _)).IsFalse();
    }

    [Test]
    public async Task Register_KeepsOnlyAllowedRedirectUris_AndNeedsOne()
    {
        await using var server = Server();
        var http = Client(server);

        var mixed = await RegisterAsync(http, $$"""{"redirect_uris":["javascript:alert(1)","{{ClaudeCallback}}","{{Redirect}}"]}""");
        await Assert.That(mixed.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var kept = (await Json(mixed)).GetProperty("redirect_uris").EnumerateArray().Select(e => e.GetString()!).ToArray();
        await Assert.That(string.Join(" ", kept)).IsEqualTo($"{ClaudeCallback} {Redirect}");

        await Assert.That((await RegisterAsync(http, "{}")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await RegisterAsync(http, """{"redirect_uris":null}""")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task HttpsAndLoopback_AreAllowed_AndTheCallbackUrlIsShownOnTheForm()
    {
        await using var server = Server();
        var http = Client(server);
        var (_, challenge) = NewPkce();

        var claude = await (await http.GetAsync(AuthorizeUrl(ClaudeCallback, challenge))).Content.ReadAsStringAsync();
        await Assert.That(claude).Contains("<strong>claude.ai</strong>");
        await Assert.That(claude).Contains($"callback URL {ClaudeCallback}");
        await Assert.That(claude).DoesNotContain("app on this computer");
        var other = await (await http.GetAsync(AuthorizeUrl("https://other.example/cb", challenge))).Content.ReadAsStringAsync();
        await Assert.That(other).Contains("<strong>other.example</strong>");
        var loopback = await (await http.GetAsync(AuthorizeUrl("http://localhost:3118/callback", challenge))).Content.ReadAsStringAsync();
        await Assert.That(loopback).Contains("app on this computer: <strong>localhost:3118</strong> (callback URL http://localhost:3118/callback)");
    }

    [Test]
    public async Task ResourceMetadata_NamesTheMcpUrl_AtBothPaths_AndTheChallengePointsThere()
    {
        await using var server = Server();
        var http = Client(server);

        foreach (var path in new[] { "/.well-known/oauth-protected-resource", "/.well-known/oauth-protected-resource/mcp" })
        {
            var doc = await Json(await http.GetAsync(path));
            await Assert.That(doc.GetProperty("resource").GetString()).IsEqualTo("http://localhost/mcp");
            await Assert.That(doc.GetProperty("authorization_servers")[0].GetString()).IsEqualTo("http://localhost");
        }

        // Before sign-in: no error code (RFC 6750 §3.1). Rejected token: invalid_token.
        var bare = await http.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
        await Assert.That(bare.Headers.WwwAuthenticate.ToString())
            .IsEqualTo("Bearer resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"");
        var rejected = await PostMcpAsync(http, "not-a-token");
        await Assert.That(rejected.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(rejected.Headers.WwwAuthenticate.ToString())
            .IsEqualTo("Bearer error=\"invalid_token\", resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"");
    }

    private static Task<HttpResponseMessage> PostMcpAsync(HttpClient http, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(request);
    }

    [Test]
    public async Task TokenEndpoint_BadRequests_AreInvalidRequest_AndNothingIsCached()
    {
        await using var server = Server();
        var http = Client(server);
        var (verifier, challenge) = NewPkce();

        async Task Expect(HttpResponseMessage response, string error)
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That((await Json(response)).GetProperty("error").GetString()).IsEqualTo(error);
            await Assert.That(response.Headers.CacheControl?.NoStore).IsTrue();
        }

        await Expect(await http.PostAsync("/token", new StringContent("{}", Encoding.UTF8, "application/json")), "invalid_request");
        await Expect(await PostForm(http, "/token", new() { ["code"] = "x" }), "invalid_request");
        await Expect(await PostForm(http, "/token", new() { ["grant_type"] = "password" }), "unsupported_grant_type");
        await Expect(await RefreshAsync(http, "garbage"), "invalid_grant");

        var ok = await ExchangeAsync(http, await SignInAsync(http, challenge), verifier);
        await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ok.Headers.CacheControl?.NoStore).IsTrue();
    }

    [Test]
    public async Task UsedCode_IsRefused_AndEndsTheSession()
    {
        await using var server = Server();
        var http = Client(server);
        var (verifier, challenge) = NewPkce();
        var code = await SignInAsync(http, challenge);
        var tokens = await Json(await ExchangeAsync(http, code, verifier));

        // Without the verifier a seen code can't end anyone's session.
        await Assert.That((await ExchangeAsync(http, code, verifier + "x")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await CallGetVehiclesAsync(http, tokens.GetProperty("access_token").GetString()!)).Contains(FakeApi.LicensePlate);

        var again = await ExchangeAsync(http, code, verifier);
        await Assert.That((await Json(again)).GetProperty("error").GetString()).IsEqualTo("invalid_grant");
        await Assert.That((await PostMcpAsync(http, tokens.GetProperty("access_token").GetString()!)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await RefreshAsync(http, tokens.GetProperty("refresh_token").GetString()!)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task UsedRefreshToken_WorksWithinGrace_ThenEndsTheSession_ButNotOthers()
    {
        var time = new ManualTime();
        await using var server = Server(time: time);
        var http = Client(server);

        async Task<JsonElement> NewSession()
        {
            var (verifier, challenge) = NewPkce();
            return await Json(await ExchangeAsync(http, await SignInAsync(http, challenge), verifier));
        }

        var first = (await NewSession()).GetProperty("refresh_token").GetString()!;
        var otherSession = (await NewSession()).GetProperty("refresh_token").GetString()!;

        var rotated = await Json(await RefreshAsync(http, first));
        var second = rotated.GetProperty("refresh_token").GetString()!;
        await Assert.That((await RefreshAsync(http, first)).StatusCode).IsEqualTo(HttpStatusCode.OK);   // a retry

        time.Now += TimeSpan.FromSeconds(31);
        var reused = await RefreshAsync(http, first);
        await Assert.That((await Json(reused)).GetProperty("error").GetString()).IsEqualTo("invalid_grant");
        await Assert.That((await RefreshAsync(http, second)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PostMcpAsync(http, rotated.GetProperty("access_token").GetString()!)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        await Assert.That((await RefreshAsync(http, otherSession)).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Restart_AndTokensFromOlderVersions_KeepSessionsAlive()
    {
        string refresh;
        await using (var before = Server())
        {
            var http = Client(before);
            var (verifier, challenge) = NewPkce();
            var tokens = await Json(await ExchangeAsync(http, await SignInAsync(http, challenge), verifier));
            refresh = (await Json(await RefreshAsync(http, tokens.GetProperty("refresh_token").GetString()!))).GetProperty("refresh_token").GetString()!;
        }

        await using var after = Server();   // nothing remembered
        var client = Client(after);
        await Assert.That((await RefreshAsync(client, refresh)).StatusCode).IsEqualTo(HttpStatusCode.OK);

        // A refresh token without family/generation, as older versions issued them.
        var legacy = new ApcoaFlowMcp.Security.OAuth.CredentialTokenService(Secret).Protect(
            new(ApcoaFlowMcp.Security.OAuth.TokenKind.Refresh, Email, Password,
                ApcoaFlowMcp.Security.OAuth.CredentialTokenService.HashApiKey("key-a"), null, null), TimeSpan.FromDays(1));
        var upgraded = await Json(await RefreshAsync(client, legacy));
        await Assert.That(await CallGetVehiclesAsync(client, upgraded.GetProperty("access_token").GetString()!)).Contains(FakeApi.LicensePlate);
        await Assert.That((await RefreshAsync(client, upgraded.GetProperty("refresh_token").GetString()!)).StatusCode).IsEqualTo(HttpStatusCode.OK);
        // Two rotations back: reuse, even for a legacy token.
        await Assert.That((await RefreshAsync(client, legacy)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }
}
