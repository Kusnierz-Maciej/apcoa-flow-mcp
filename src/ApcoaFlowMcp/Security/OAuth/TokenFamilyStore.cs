using Microsoft.Extensions.Options;

namespace ApcoaFlowMcp.Security.OAuth;

/// <summary>
/// In-memory record of which authorization codes and refresh tokens were used, so both are single use. Every sign-in
/// is one "family": its code, and the refresh tokens rotated from it (numbered by generation). Holds random ids and
/// counters only — never credentials or tokens — with at most one code and one refresh entry per sign-in.
/// <para>
/// Reuse ends the family: its refresh tokens and its access tokens stop working, so a stolen token and the one it was
/// copied from die together (RFC 9700 §4.14.2). A token rotated less than
/// <see cref="OAuthOptions.RefreshTokenReuseGrace"/> ago is still accepted (lost answer, parallel refresh).
/// </para>
/// <para>
/// A restart forgets everything: sessions go on (the first token seen of a family sets its generation), but tokens
/// used or ended before it are accepted again until they expire. Removing the API key remains the lasting kill switch.
/// </para>
/// </summary>
public sealed class TokenFamilyStore(IOptions<OAuthOptions> options, TimeProvider time)
{
    private sealed record Family(long Generation, DateTimeOffset RotatedAt, bool Revoked, DateTimeOffset Expires);

    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(10);

    private readonly OAuthOptions _options = options.Value;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _usedCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Family> _families = new(StringComparer.Ordinal);
    private DateTimeOffset _nextPrune;

    /// <summary>True the first time a family's code is used; a second use returns false and ends the family.</summary>
    public bool TryUseCode(string familyId)
    {
        lock (_lock)
        {
            var now = Prune();
            // Entries outlive the code itself by a minute: token expiry is rounded to whole seconds.
            if (_usedCodes.TryAdd(familyId, now + _options.AuthorizationCodeLifetime + TimeSpan.FromMinutes(1)))
                return true;

            Revoke(familyId, now);
            return false;
        }
    }

    /// <summary>
    /// Uses a refresh token of the given generation. Returns the generation for the new refresh token, or null when the
    /// family has ended or the token was used before (which ends the family).
    /// </summary>
    public long? TryRotate(string familyId, long generation)
    {
        lock (_lock)
        {
            var now = Prune();
            if (_families.TryGetValue(familyId, out var family))
            {
                if (family.Revoked)
                    return null;

                if (generation < family.Generation)
                {
                    if (generation == family.Generation - 1 && now - family.RotatedAt < _options.RefreshTokenReuseGrace)
                    {
                        // A retry: same generation as the first answer. The grace still counts from that first use.
                        _families[familyId] = family with { Expires = FamilyExpiry(now) };
                        return family.Generation;
                    }

                    Revoke(familyId, now);
                    return null;
                }
            }

            // Current token, or one ahead of what we know (state lost in a restart): move on from it.
            var next = generation + 1;
            _families[familyId] = new Family(next, now, Revoked: false, FamilyExpiry(now));
            return next;
        }
    }

    /// <summary>Whether a token's family was ended by reuse. Tokens without a family (older versions) never are.</summary>
    public bool IsRevoked(string? familyId)
    {
        if (familyId is null)
            return false;
        lock (_lock)
            return _families.TryGetValue(familyId, out var family) && family.Revoked;
    }

    private void Revoke(string familyId, DateTimeOffset now)
    {
        var generation = _families.TryGetValue(familyId, out var family) ? family.Generation : 0;
        _families[familyId] = new Family(generation, now, Revoked: true, FamilyExpiry(now));
    }

    // Until no token issued so far can still be valid (access ≤ refresh lifetime, validated at startup).
    private DateTimeOffset FamilyExpiry(DateTimeOffset now) => now + _options.RefreshTokenLifetime + TimeSpan.FromMinutes(1);

    private DateTimeOffset Prune()
    {
        var now = time.GetUtcNow();
        if (now < _nextPrune)
            return now;
        _nextPrune = now + PruneInterval;
        foreach (var (id, expires) in _usedCodes)
            if (expires <= now) _usedCodes.Remove(id);
        foreach (var (id, family) in _families)
            if (family.Expires <= now) _families.Remove(id);
        return now;
    }
}
