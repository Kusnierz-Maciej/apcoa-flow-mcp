namespace ApcoaFlowApiClient.Auth;

/// <summary>
/// Checks an e-mail + password with one password grant, for the MCP's OAuth sign-in page. Tells a wrong password
/// (<see cref="TokenGrantOutcomeKind.Rejected"/>) from an API problem (<see cref="TokenGrantOutcomeKind.ApiError"/>).
/// Waits for the whole login, up to 100 s, and keeps the token for the first tool call.
/// </summary>
public interface IApcoaFlowLoginValidator
{
    Task<TokenGrantOutcome> ValidateAsync(ApcoaFlowCredentials credentials, CancellationToken ct = default);
}

public sealed class ApcoaFlowLoginValidator(TokenStore tokens) : IApcoaFlowLoginValidator
{
    public Task<TokenGrantOutcome> ValidateAsync(ApcoaFlowCredentials credentials, CancellationToken ct = default) =>
        tokens.SignInAsync(credentials, ct);
}
