# Configuration

Set in the compose file (or `.env` for secrets) using the `Section__Key` convention. Every key has its default
built into the image (`appsettings.json`); the compose files list every non-secret setting with its default,
commented out. Setup: [Running with Docker Compose](../src/ApcoaFlowMcp/docker/README.md). Details below the table.

| Setting | Default | |
|---|---|---|
| `Security__AllowedApiKeys__N` | — | MCP API keys (secret). At least one while keys are required. |
| `Security__TokenSecret` | — | Required (secret). ≥ 32 chars, stable; secures OAuth tokens. |
| `Security__RequireMcpApiKey` | `true` | `false` drops the API-key gate (APCOA email + password still required). |
| `OAuth__AuthorizationCodeLifetime` / `__AccessTokenLifetime` / `__RefreshTokenLifetime` | `00:01:00` / `01:00:00` / `365.00:00:00` | Code: how long the client has to swap the one-time code it gets after a successful sign-in for tokens (done automatically within a second; the sign-in form itself has no time limit). Access: lifetime of the token sent on every call (renewed silently). Refresh: how long a client may stay idle before signing in again. |
| `OAuth__RefreshTokenReuseGrace` | `00:00:30` | How long a refresh token still works after it was replaced (lost answer, parallel refresh); later reuse ends the session. `00:00:00` = strictly single use, at most `00:05:00`. |
| `ApcoaFlow__CurrentLocationRadiusMeters` | `300` | Default search radius for the current-location tools. |
| `ApcoaFlow__Email` / `ApcoaFlow__Password` | — | stdio mode only (required there). |
| `Prompts__Enabled` | `true` | `false` removes the MCP prompts (and their completions). |
| `RateLimit__TokenLimit` / `RateLimit__ReplenishmentPeriod` | `10` / `00:00:01` | Client-side limit on APCOA calls: a burst, then one call per period (extra calls wait). Loosen at your own risk. |
| `Resilience__TotalTimeout` / `__AttemptTimeout` / `__MaxRetries` / `__MaxRetryDelay` | `00:00:10` / `00:00:04.5` / `2` / `00:00:00.5` | Time limits and retries of one APCOA request — see [below](#timeouts-and-retries). |
| `Resilience__LoginWait` / `__SecondLoginAfter` / `__LoginTimeout` | `00:00:20` / `00:00:30` / `00:01:40` | How a slow APCOA sign-in is handled — see [below](#timeouts-and-retries). |
| `Telemetry__Enabled` / `Telemetry__OtlpEndpoint` | `false` / `http://localhost:4317` | OpenTelemetry export of traces + logs — see [OPENTELEMETRY.md](OPENTELEMETRY.md). |
| `Logging__LogLevel__Default` | `Information` | App logs: one line per tool call, sign-in, APCOA login and token refresh. |
| `Logging__LogLevel__Microsoft.AspNetCore` / `…Microsoft.AspNetCore.Hosting.Diagnostics` | `Warning` / `Information` | Framework noise (routing, result writing) off; one start + one finished line (status, duration) per HTTP request kept. |
| `Logging__LogLevel__System.Net.Http.HttpClient` | `Information` | Each outbound APCOA call with status and duration (4 lines per call; query strings are shown as `?*`). Set `Warning` to quiet it. |
| `Logging__LogLevel__ModelContextProtocol` | `Information` | Each MCP method handled (timing, client name) and every tool result (`IsError`). |
| `Logging__Console__…` | `simple`, single-line, scopes on | Console format; the Synology compose sets it explicitly for `docker logs`. |

## Current location

- **ApcoaFlow__CurrentLocationRadiusMeters** — default search radius for the current-location tools (a tool may
  override it per call).

## Prompts

- **Prompts__Enabled** — `true` (default) advertises the MCP prompts ([MCP tools](MCP-TOOLS.md#prompts)) and their
  argument completions; `false` removes them.

## Rate limit

Every call to APCOA (login and token refresh included) goes through one client-side token bucket, so the server
never hammers the backend. Calls over the limit wait rather than fail.

- **RateLimit__TokenLimit** — burst size: calls allowed back to back (default `10`, 1–1000).
- **RateLimit__ReplenishmentPeriod** — one more call is allowed per period once the burst is used
  (default `00:00:01`, i.e. 1 call/s; must be > 0 and ≤ 1 minute). Loosen at your own risk.

## Timeouts and retries

What is retried and why, with the measured times: [API notes](API-NOTES.md#timeouts-and-retries). One tool call makes
several APCOA requests, so it can take longer than one request's limit.

- **Resilience__TotalTimeout** — the longest one request may take: attempts, pauses and waiting for the rate limit
  (default `00:00:10`, at most 5 minutes, not shorter than the attempt limit). A sign-in comes on top.
- **Resilience__AttemptTimeout** — one attempt (default `00:00:04.5`, `00:00:00.1`–`00:01:00`). Starts and extensions
  have a single attempt and get the whole total limit.
- **Resilience__MaxRetries** — extra attempts after a temporary failure (default `2`, 0–5; `0` = off). Starts and
  extensions are never repeated once they may have reached APCOA.
- **Resilience__MaxRetryDelay** — the longest pause before a retry (default `00:00:00.5`, at most 10 s).
- **Resilience__LoginWait** — how long a tool call waits for the APCOA sign-in (default `00:00:20`). After that it answers
  "try again in about a minute" and the sign-in goes on in the background.
- **Resilience__SecondLoginAfter** — when a sign-in that hasn't answered gets a second one next to it (default
  `00:00:30`; the `LoginTimeout` value or more = never).
- **Resilience__LoginTimeout** — when a sign-in is given up (default `00:01:40`, at most 5 minutes, not shorter than
  `LoginWait`).
