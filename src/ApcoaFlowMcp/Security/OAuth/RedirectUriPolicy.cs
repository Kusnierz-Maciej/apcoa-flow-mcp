namespace ApcoaFlowMcp.Security.OAuth;

/// <summary>
/// Which redirect URIs an authorization code may be sent to: any <c>https://</c> address, or <c>http://</c> on a
/// loopback host and any port (native clients such as Claude Code, RFC 8252 §7.3). Nothing else — a
/// <c>javascript:</c> URI would run on the sign-in page. Registration is open, so a list of registered URIs wouldn't
/// tell good clients from bad; instead the sign-in page shows the user where the sign-in goes.
/// </summary>
public static class RedirectUriPolicy
{
    public static bool IsAllowed(string? redirectUri) =>
        Parse(redirectUri) is { } uri && (uri.Scheme == Uri.UriSchemeHttps || IsLoopbackHost(uri));

    /// <summary>An allowed URI on <c>localhost</c>, <c>127.0.0.1</c> or <c>[::1]</c>.</summary>
    public static bool IsLoopback(string? redirectUri) => Parse(redirectUri) is { } uri && IsLoopbackHost(uri);

    private static bool IsLoopbackHost(Uri uri) => uri.Host is "localhost" or "127.0.0.1" or "[::1]";

    // Printable ASCII, no backslash, fragment or user info: nothing the browser could read differently than we do, and
    // no look-alike host on the sign-in page ("https://claude.ai@evil.example", non-ASCII letters).
    private static Uri? Parse(string? redirectUri) =>
        redirectUri is not null
        && redirectUri.All(c => c is > ' ' and <= '~' and not ('\\' or '#'))
        && (redirectUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || redirectUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        && Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)
        && uri.UserInfo.Length == 0
        && !redirectUri.Split('/')[2].Contains('@')
        && uri.Host.Length > 0
            ? uri
            : null;
}
