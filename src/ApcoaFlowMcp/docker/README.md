# Running with Docker Compose

Release images are published to GitHub Container Registry for `linux/amd64` and `linux/arm64`:
`ghcr.io/kusnierz-maciej/apcoa-flow-mcp:<tag>` (e.g. `v2.0.0`, see the
[releases](https://github.com/Kusnierz-Maciej/apcoa-flow-mcp/releases)) and `:latest`. No build or clone required.

## Setup

1. Copy a compose file from this folder as `docker-compose.yml`:
   - [`docker-compose.prod.yml`](docker-compose.prod.yml): clean, generic production setup. Start here for any host.
   - [`docker-compose.synology.yml`](docker-compose.synology.yml): the same plus a human-readable `simple` console
     logging block for `docker logs` on the NAS.

   All settings have sensible defaults built in; override any of them with environment variables in the compose
   file (`Section__Key` convention). Each compose file lists the non-secret keys commented out, so you can see every
   knob in one place. Reference: [Configuration](../../../docs/CONFIGURATION.md). The server keeps no data on disk:
   no volume is needed.
2. Copy [`.env.example`](.env.example) next to it as `.env` and set the secrets:

   ```
   # Required: API key(s) that gate access. Any long random string works — a GUID is a good choice.
   # Generate one with:  uuidgen   (macOS/Linux)   or   [guid]::NewGuid()  (PowerShell)
   # Add more keys for more users; removing one and restarting ends every session created with it.
   Security__AllowedApiKeys__0=00000000-0000-0000-0000-000000000000

   # Required for OAuth: a long (min 32 chars), STABLE random secret — the key that secures session
   # tokens. Changing it invalidates all issued tokens (everyone must re-authorize). The server
   # refuses to start if it is unset, too short, or left at this placeholder.
   Security__TokenSecret=change-me-to-a-long-random-secret
   ```

   If a value contains `$`, escape each one as `$$` (Docker Compose variable interpolation). Example: `p@$w0rd!` →
   `p@$$w0rd!`
3. Start it:

   ```sh
   docker compose up -d
   ```

   It listens on host port `9012`. Every setting is checked at start; on invalid configuration the server exits
   with code 1 and lists every problem (`docker logs apcoa-flow-mcp`).

## Reverse proxy (HTTPS)

The server must be publicly reachable from the internet and served over **HTTPS** (the session tokens carry
encrypted credentials). If it's on a local NAS, expose it via a tunnel such as
[Cloudflare Tunnel](https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/) or ngrok — both
terminate TLS for you.

The server honors `X-Forwarded-Proto` and `X-Forwarded-Host`, so the OAuth discovery metadata it publishes (issuer,
authorize/token/register endpoints) uses the public `https://` scheme and host rather than the container's internal
`http://…:8080`. Your proxy must forward those headers (Cloudflare Tunnel, ngrok, nginx/Traefik/Caddy all do by
default). If the metadata comes back with `http://` URLs, OAuth client registration from claude.ai will fail — check
that the proxy forwards `X-Forwarded-Proto`.

## Connecting a client

How sign-in works and its options: [Sign-in and security](../../../docs/AUTHENTICATION.md).

### claude.ai

1. Go to **claude.ai** → Settings → **Connectors** → **Add custom connector**
2. Enter your server URL, **including the `/mcp` suffix**: `https://your-host/mcp`
3. Under **Authentication**, choose:
   - **OAuth** (recommended) — you'll be taken to the login screen to enter your API key + APCOA email/password; or
   - (legacy) **No sign-in** + **Request headers** `X-Api-Key` and `Authorization: Basic <base64(email:password)>`
     — works, but stores your APCOA password in the connector settings.
4. Click **Add**

### Claude Code

**OAuth (recommended; required by clients that don't allow custom headers):**

```json
{
  "mcpServers": {
    "apcoa-flow": {
      "type": "http",
      "url": "https://your-host/mcp"
    }
  }
}
```

The client discovers the OAuth endpoints automatically and opens a **login screen** for the user's API key + APCOA
email/password. If something is wrong, the page says so under the field concerned (the API key, or email +
password) and keeps everything typed — nothing is cleared or sent back by the server. The session is refreshed
silently, so the user does not have to log in again unless their API key is removed or their APCOA password
changes. If the password changes, tool calls return a plain "reconnect this connector" error — disconnect and
connect it again.

**Header auth (legacy — prefer OAuth; the password ends up in the client config):**

```json
{
  "mcpServers": {
    "apcoa-flow": {
      "type": "http",
      "url": "https://your-host/mcp",
      "headers": {
        "X-Api-Key": "your-api-key-from-.env",
        "Authorization": "Basic <base64(email:password)>"
      }
    }
  }
}
```

Multiple users can share one server instance, each passing their own credentials — no server restart required.
Running the server locally as a subprocess (stdio) instead: [Development](../../../docs/DEVELOPMENT.md#stdio-mode).

## Upgrade

Change the image tag in `docker-compose.yml` (or keep `latest`), then:

```sh
docker compose pull && docker compose up -d
```

> After updating the server, refresh the connector's tool list (claude.ai: Settings → Connectors → APCOA Flow →
> Refresh tool list) so the client picks up changed tool descriptions.

## Logs

```sh
docker logs apcoa-flow-mcp -f
```

One line per tool call, sign-in, APCOA login and token refresh; levels in
[Configuration](../../../docs/CONFIGURATION.md). OpenTelemetry export is off by default:
[OpenTelemetry](../../../docs/OPENTELEMETRY.md).
