# Development

Built on .NET 10 and ASP.NET Core. Working with Claude Code: [CLAUDE.md](../CLAUDE.md) (sandbox, Inspector CLI,
live-test rules). Shared patterns across our unofficial-API MCP servers:
[unofficial-mcp-framework](https://github.com/Kusnierz-Maciej/unofficial-mcp-framework).

## Local run

Run the HTTP host:

```bash
dotnet run --project src/ApcoaFlowMcp
# Server starts at http://localhost:5200 (loopback only)
```

The HTTP host needs a token secret (min 32 chars) and, unless `Security:RequireMcpApiKey` is `false`,
at least one API key — set them once via user-secrets:

```bash
dotnet user-secrets --project src/ApcoaFlowMcp set "Security:AllowedApiKeys:0" "dev-key"
dotnet user-secrets --project src/ApcoaFlowMcp set "Security:TokenSecret" "dev-token-secret-at-least-32-chars-long"
```

Test it with the official [MCP Inspector](https://github.com/modelcontextprotocol/inspector)
(`npx @modelcontextprotocol/inspector`, needs Node): transport **Streamable HTTP**, URL
`http://localhost:5200/mcp`, **Connect** — the sign-in page opens; use `dev-key` + your APCOA account. Claude
Code works the same way, or send the legacy headers (`X-Api-Key: dev-key` +
`Authorization: Basic base64(email:password)`). For stdio:
`npx @modelcontextprotocol/inspector -e ApcoaFlow__Email=… -e ApcoaFlow__Password=… dotnet run --project src/ApcoaFlowMcp -- --stdio`.
The Inspector's CLI mode (scripted `tools/list --strict`, tool calls) is described in `CLAUDE.md`.

To see exactly what goes over the wire, use the diagnostic sandbox — see `CLAUDE.md`
(`dotnet run --project src/ApcoaFlow.Sandbox`). Write tests only on a parking with a dated 0.00 quote for
the test car (see "Test parkings" in [API notes](API-NOTES.md)); any other start can cost money.
When APCOA changes its API or ships a new app version, [Recon](RECON.md) covers how to find out what
changed (capturing the web app, reading HARs, diffing the app's code; tools in `tools/recon/`).

Claude Code config (`.mcp.json` in the project root or `~/.claude/mcp.json`):

```json
{
  "mcpServers": {
    "apcoa-flow": {
      "type": "http",
      "url": "http://localhost:5200/mcp"
    }
  }
}
```

## stdio mode

For MCP clients that launch the server as a subprocess, run it with `--stdio`. The server then talks MCP over
stdin/stdout instead of HTTP, and logs go to stderr. There is no HTTP endpoint, so the API key is not used. The
APCOA Flow account is read from environment variables:

```bash
ApcoaFlow__Email=your@email.com ApcoaFlow__Password=yourpassword \
  dotnet run --project src/ApcoaFlowMcp -- --stdio
```

Example client configuration:

```json
{
  "mcpServers": {
    "apcoa-flow": {
      "command": "dotnet",
      "args": ["run", "--project", "src/ApcoaFlowMcp", "--", "--stdio"],
      "env": {
        "ApcoaFlow__Email": "your@email.com",
        "ApcoaFlow__Password": "yourpassword"
      }
    }
  }
}
```

## Tests

Tests use TUnit (run via Microsoft.Testing.Platform) and come in three kinds:

- **Unit** (`ApcoaFlowMcp.Tests`) — tools against a mocked API (through the same caching decorator the server
  uses), tool errors, annotations and schemas, telemetry tags, the startup settings validators, and the whole OAuth
  flow against an in-memory server. No credentials, no network.
- **Offline** (`ApcoaFlowApiClient.Tests`, no `LiveApi` category) — the API client against a fake network: sign-in,
  token refresh and re-login, the retry after a refused token, time limits, retries and slow sign-ins (`ResilienceTests`), request and response formats. No credentials, no
  network.
- **Live** (`[Category("LiveApi")]`) — exercise the real APCOA Flow API to catch upstream changes. These need
  credentials and are opt-in; they never run unless you filter them in.

Run every non-live test (unit + offline — fast, no account needed):

```bash
dotnet test --solution src/ApcoaFlowMcp.slnx --treenode-filter '/**[Category!=LiveApi]'
```

Credentials for the live tests (never stored in the repo):

```bash
dotnet user-secrets --project src/ApcoaFlowApiClient.Tests set "ApcoaFlow:Email" "your@email.com"
dotnet user-secrets --project src/ApcoaFlowApiClient.Tests set "ApcoaFlow:Password" "yourpassword"
```

The tests and the diagnostic sandbox (`src/ApcoaFlow.Sandbox`) share the user-secrets id `apcoa-flow-api-tests`;
the server's own secrets live under `apcoa-flow-mcp`. Keep the same credentials in both (repeat the commands above
with `--project src/ApcoaFlowMcp`). Environment variables override user-secrets (handy for CI or a one-off run):

```bash
ApcoaFlow__Email=your@email.com ApcoaFlow__Password=yourpassword \
  dotnet test --project src/ApcoaFlowApiClient.Tests --treenode-filter '/**[Category=LiveApi]'
```

### Live tests

**Live tests** are the contract check for the unofficial APCOA Flow API: every API behaviour the server relies on
has one (listed in [API notes](API-NOTES.md#contracts-guarded-by-live-tests)). They run nightly in
CI against the latest release, and an issue is opened (or updated) when they fail. They:

- run **one at a time** (never in parallel) — one real account, one rate limit;
- stop at once when the test account's e-mail or password isn't set (or is empty, as an unset CI secret is): every
  live test fails within a second with how to set them, and nothing calls the API;
- focus on **free options**: read-only checks of search, free time in quotes and parking details, plus one free
  session cycle per run on a parking from a saved list of free test parkings (shop parkings free every day for
  their free time), right after a dated quote says 0.00; the run fails when none of them is free, so the list gets
  refreshed. Nothing paid, and nothing relies on a grace period;
- need **two cars on the test account** (a shop's free time is per car, and the prices a parking lists belong to
  one of the account's cars — the API's default, which is set when a car is added and can't be changed in the app —
  so only a second car shows both; a live test fails when the second car is missing). Tests use the first registered
  vehicle (never a hard-coded plate);
- end any running session once when the run starts (so a crashed run is cleaned up by the next one) and after each
  test class;
- make one wrong-password login per run;
- show warnings even on a passing run (a GitHub annotation and a line in the job summary) when a saved test parking
  changed or the map shows a new country;
- check the zoomed-out map still shows parkings in every country we know (failing when one disappears, warning about
  a new one), that prices in every country parse with their currency, and that the price rows still come in the
  order asked (and read as the app shows them).

Pull requests run only the unit + offline tests — including the whole OAuth sign-in flow against an in-memory
server with a mocked APCOA (`OAuthFlowTests`) — plus `tools/inspector-check.sh` in its offline mode: the official MCP
Inspector against the real host (`tools/list --strict`, the expected tools, prompts and titles; Inspector version
pinned in the workflow).

## More

- [API notes](API-NOTES.md): what the APCOA Flow API really does, test parkings, and the contracts the live tests guard
- [Recon](RECON.md): how to find out what the API does (web app capture, HARs, the app's code)
- [Pay-on-exit findings](PAY-ON-EXIT-FINDINGS.md): why barrier car parks aren't supported yet
- [MCP tools](MCP-TOOLS.md): inputs, outputs, edge cases
