# apcoa-flow-mcp

Your [APCOA Flow](https://www.apcoa.pl/krotkotrwale-parkowanie/opcje-rezerwacji-i-platnosci/apcoa-flow) parking in
Claude and other AI assistants. Connect it once, then ask "start a free parking session at Biedronka", "how much is
two hours here?" or "end my parking" in plain words: the assistant finds the parking, checks the price and starts or
ends the session for you. Self-hosted, as a Docker container. It's an MCP server, the standard way to give AI
assistants new tools.

> **Unofficial.** Not affiliated with or endorsed by APCOA. It uses the same undocumented API the APCOA Flow app
> uses, which may change without notice. A nightly check against the live service catches such changes early.

![Release](https://img.shields.io/github/v/release/Kusnierz-Maciej/apcoa-flow-mcp)
![API compatibility](https://img.shields.io/github/actions/workflow/status/Kusnierz-Maciej/apcoa-flow-mcp/verify-api-contract.yml?label=APCOA%20Flow%20api%20compatibility)
![Last check](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fapi.github.com%2Frepos%2FKusnierz-Maciej%2Fapcoa-flow-mcp%2Factions%2Fworkflows%2Fverify-api-contract.yml%2Fruns%3Fstatus%3Dcompleted%26per_page%3D1&query=%24.workflow_runs%5B0%5D.run_started_at&label=last%20check&cacheSeconds=300)

## What it can do

- **Find parkings** by name, brand ("Biedronka"), town, street or near you, with their free time and prices as the
  APCOA Flow app shows them. Parkings in Poland, Sweden, Norway, Denmark, Italy, Austria, Germany, Ireland and the UK.
- **Check the price** of a stay before you start, including any free time for your car.
- **Start a session**: a free one with no risk of paying, a paid one after you confirm the exact price, or one at
  the parking you're at right now.
- **Extend or end** a running session, see what's running and how much time is left.
- **See your history** and what parking cost you, e.g. this month.
- **Ready-made shortcuts** in Claude's "+" menu or as slash commands: park free here, park free at a named parking,
  end parking, parking costs.
- **Each person uses their own APCOA Flow account**, signing in on the connector's sign-in page. Passwords aren't
  stored on the server.

**Starting a session can cost money.** Free sessions start at once; a paid one is never started until you confirm
its price, and it's charged to the account's default saved card. Times are the parking's local time, amounts are in
its currency.

### Known limitations

- Paid sessions use only the account's **default** payment method, and only a saved card (no 3-D Secure, Apple Pay
  or payment pages).
- Barrier car parks where you pay when you leave (pay on exit) and plate-recognition parkings can't be started here.
- Sign-in needs an e-mail and password, with the e-mail verified in the APCOA Flow app.
- APCOA's sign-in is sometimes slow (over a minute after a long pause): the first request may ask you to try again shortly.
- Not supported: promo codes, booking ahead, favourites, adding vehicles or payment methods, EV charging,
  permits and season tickets, receipts or invoices.

All the details: [MCP tools](docs/MCP-TOOLS.md#known-limitations).

## Running it

Images for `linux/amd64` and `linux/arm64`: `ghcr.io/kusnierz-maciej/apcoa-flow-mcp` (`latest` or a version tag).

Use Docker Compose: [Running with Docker Compose](src/ApcoaFlowMcp/docker/README.md) has ready compose files and an
`.env` template, and shows how to connect claude.ai, Claude Code and other clients. In short: set an API key and a
token secret in `.env`, `docker compose up -d`, then in claude.ai go to Settings → Connectors → **Add custom
connector** with `https://your-host/mcp` and sign in with the API key and your APCOA Flow e-mail and password.

## Hosting

Any Docker host works: a home server, a NAS (a Synology compose file is included), a Raspberry Pi, a small VPS. No
database or volumes, little memory.

claude.ai connects from Anthropic's servers, so the service must be reachable from the internet **over HTTPS**: put
it behind a reverse proxy (Caddy, Traefik, Nginx Proxy Manager…) or a tunnel (Cloudflare Tunnel, ngrok). Only people
with one of your API keys can sign in, and each of them still needs their own APCOA Flow account.

## Documentation

- [Running with Docker Compose](src/ApcoaFlowMcp/docker/README.md): setup, reverse proxy, connecting clients,
  upgrades
- [MCP tools](docs/MCP-TOOLS.md): every tool and prompt, with inputs and example outputs, and the known limitations
- [Sign-in and security](docs/AUTHENTICATION.md): how sign-in works, API keys, sessions
- [Configuration](docs/CONFIGURATION.md): every setting with its default
- [OpenTelemetry](docs/OPENTELEMETRY.md): sending traces and logs to a collector
- [Development](docs/DEVELOPMENT.md): local runs, stdio mode, tests, the APCOA Flow API notes and diagnostics

## License

[MIT](LICENSE).
