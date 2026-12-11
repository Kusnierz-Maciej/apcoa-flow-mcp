# Sign-in and security

The server runs in one of **two transport modes**, and HTTP mode offers **three authentication methods**:

| Transport | How it's used | Auth methods | APCOA credentials come from |
|---|---|---|---|
| **HTTP** (default) | Remote server; clients connect to `…/mcp` over the network. Serve over **HTTPS** in production. | **1. OAuth 2.1** (recommended) — client runs the login flow; **2. `X-Api-Key` + `Authorization: Basic`** headers (legacy) | Per user: the OAuth login screen, or the `Basic` header |
| **stdio** (`--stdio`) | Client spawns the server as a local subprocess; MCP over stdin/stdout. | **3. none** — local process, no gate | A single account from `ApcoaFlow__Email` / `ApcoaFlow__Password` |

The three auth methods:

1. **OAuth 2.1** *(HTTP)* — the standard flow for remote clients, and the **only** option for clients
   that can't send custom headers (e.g. ChatGPT, some claude.ai setups). The client discovers the
   endpoints and opens a login screen where the user enters an **API key** (from
   `Security__AllowedApiKeys`) plus their **own APCOA email + password** (the e-mail must be verified in the
   APCOA Flow app). Credentials are validated
   against APCOA at login (usually 7–8 s, sometimes over a minute: if a reverse proxy in front gives up sooner, just
   submit the form again, the sign-in goes on in the background) and then stored only inside an encrypted, client-held session token — never on
   the server. Requires `Security__TokenSecret` (min 32 chars) — the key that secures those tokens;
   keep it stable, and note that **changing it invalidates every issued token**. Removing a key from
   `Security__AllowedApiKeys` and restarting likewise ends every session created with it. Sessions
   refresh silently; token lifetimes are settings (defaults: code 1 minute, access token 1 hour,
   refresh token 365 days — the refresh lifetime is how long a client may stay idle before signing in
   again): `OAuth__AuthorizationCodeLifetime` (≤ 10 minutes), `OAuth__AccessTokenLifetime`,
   `OAuth__RefreshTokenLifetime` (≥ the access lifetime).
   - **Where a sign-in may go:** any `https://` address, or `http://localhost`, `127.0.0.1` or `[::1]` on any port
     (local apps). The sign-in page shows the host and the full callback URL: check that it's the app you're
     connecting (claude.ai: `https://claude.ai/api/mcp/auth_callback`) before typing your password. Nothing to
     configure.
   - **Single use:** an authorization code works once, and each refresh replaces the refresh token. Using an old one
     again ends that session and you sign in again; a 30-second grace (`OAuth__RefreshTokenReuseGrace`) covers clients
     that lost the answer. This record is kept in memory: a restart keeps sessions working, but forgets which tokens
     were used or ended, so to end access for good remove the API key and restart.
2. **`X-Api-Key` + `Authorization: Basic`** *(HTTP, legacy)* — for clients that support custom headers. The
   `X-Api-Key` must match a configured key; the `Basic` header carries `base64(email:password)`. Still
   supported, but prefer OAuth: with headers your APCOA password sits in the client's config in plain text.
3. **stdio config account** *(stdio only)* — no network, no gate; the single APCOA account is read from
   `ApcoaFlow__Email` / `ApcoaFlow__Password`. OAuth and `X-Api-Key` do not apply in stdio mode
   ([Development](DEVELOPMENT.md#stdio-mode)).

> HTTP mode has **no default APCOA account** — every HTTP client supplies its own credentials via
> method 1 or 2.
>
> **Disabling the API-key gate:** set `Security__RequireMcpApiKey=false` for a trusted/private
> deployment. The `X-Api-Key` check is dropped and the OAuth login screen no longer asks for an API
> key — APCOA email + password are still required. Default is `true`; while it is on, at least one
> `Security__AllowedApiKeys__N` must be configured or the HTTP server refuses to start.
>
> **Startup validation:** every setting is checked when the server starts. On invalid configuration
> it exits with code 1 and lists every problem on stderr.

All settings: [Configuration](CONFIGURATION.md).
