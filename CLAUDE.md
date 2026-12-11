# CLAUDE.md

Guidance for Claude Code when working in this repository.

## Framework guidelines

This server follows the shared guidelines for our unofficial-API MCP servers in **unofficial-mcp-framework**
(`~/GitPersonal/unofficial-mcp-framework`, https://github.com/Kusnierz-Maciej/unofficial-mcp-framework);
listonic-mcp (`~/GitPersonal/listonic-mcp`) is the reference implementation. Start from its `README.md` index and
open only the topic you need.

- Before changing a cross-cutting pattern (auth/OAuth, tool registration and errors, rate limiting, sandbox, live
  contract tests, telemetry, configuration, CI/release), read the matching guideline.
- When apcoa gets a new or better pattern, update the guidelines too: the guideline file, `status/alignment.md`,
  and a new dated, tagged version in its `CHANGELOG.md` with an "Act on:" line per server.

## Debugging API / MCP issues — use ApcoaFlow.Sandbox

The server gets the API client through **`CachingApcoaFlowApi`** (registered by `AddCachingApcoaFlowApiClient`; it
remembers what passes by, e.g. each parking's time zone). `src/ApcoaFlowMcp/BannedSymbols.txt` makes registering the
plain client or creating one by hand a compile error (RS0030) — add caching there, not around individual calls.

The API client is `src/ApcoaFlowApiClient`; what the API does (hosts, sign-in, endpoints, quirks, test parkings) is
in `docs/API-NOTES.md`.

When diagnosing an API or MCP problem (unexpected status codes, odd response bodies, auth/header issues, retry
behaviour), use the **`src/ApcoaFlow.Sandbox`** project. It drives the real API client (same handler chain as
the MCP) and dumps **every HTTP exchange in full** — request line, all headers (including the bearer token), request
body (including the login form), response status, headers and body — so wire behaviour can be inspected directly.

```sh
dotnet run --project src/ApcoaFlow.Sandbox                   # list scenarios
dotnet run --project src/ApcoaFlow.Sandbox -- account         # run one
```

Each run writes `src/ApcoaFlow.Sandbox/out/<UTC-timestamp>/` containing one `NNNN_METHOD_path.http` file per
exchange, plus `run.log` (notes and the client's own log lines) and `meta.txt`. The run prints the dump directory
path at the end — read the `.http` files there to analyse the issue.

- Add a new probe by implementing `IScenario` (in `Scenarios/`) and registering it in `ScenarioRegistry`. Each
  scenario carries a WHAT/WHY/FOUND doc header; write findings as **dated** lines (`FOUND (2026-11-27): …`) so it's
  clear when the API last behaved that way. All read-only except `postpay-session` (below): `login` (password + refresh grants, e-mail and phone),
  `account` (profile, vehicles, payment methods, sessions, history), `find-parkings` (search, bounding box, parking
  details, outlines), `quotes` (prices, free window), `parking-pricing` (the hourly price curve via `priceOptions`), `day-max` (the curve vs "Max day price" vs a 24 h
  quote, local/UTC midnight marked; `SANDBOX_QUERIES`),
  `countries` (one parking per country: currency, rules, payment), `free-candidates` (parkings free right now for the
  test car, and for how long), `free-time-candidates` (scans PL parkings by name — `SANDBOX_NAME_REGEX`, default shops,
  shopping centres, churches, cemeteries — for free time now and at next week's Monday 03:25 / Wednesday 14:00 /
  Saturday 10:00, flags post-pay; refreshes the live tests' `FreeTestParkings`), `investigate-parking` (one parking,
  `SANDBOX_PARKING_ID=<id>`: details, rules, price rows, payment methods, quotes now and on each weekday),
  `paid-candidates` (cheap parkings that charge now, quotes only), `timings` (latency of every read call,
  logins first / warm, idle connection, burst; ~11 min, `SANDBOX_ROUNDS`; needs `Resilience__*` overrides for raw times, see its header), `expired-token` (~66 min, run in the background).
  **`postpay-session` WRITES and may cost money**: one real post-pay session at `SANDBOX_PARKING_ID`
  (`SANDBOX_ALLOW_PAID=yes`, `SANDBOX_PLAN_MINUTES` ≤ 60, optional `SANDBOX_STOP_AFTER_MINUTES`), watched every minute
  with `PROGRESS` lines and the time left, then the bill. Run it only with the user's OK for that run, after telling
  them the expected and worst-case cost (see "Safety" below).
- **When the web app knows a flow we haven't seen**, drive it in the Chrome DevTools MCP: sign in with
  `tools/chrome/login-inject.sh` (manual sign-in there fails on the bot check; the script's header has the steps),
  turn on `guard.js` as `navigate_page(initScript=…)` on every load (blocks writes), capture the calls, then write a
  sandbox scenario that replays them through the client. The scenario is what we keep.
- **When APCOA changes the API or ships a new app version**, follow [`docs/RECON.md`](docs/RECON.md): which method
  to use when, HAR reading (`tools/recon/web/har.py`; never load a HAR whole), reading the app's code
  (`endpoints.py` on the web build, `extract.sh` on the APK) and diffing against the committed baselines in
  `tools/recon/extract/`. Raw captures go to the gitignored `tools/recon/captures/` and `tools/recon/work/`.
- The dump handler is attached as the innermost handler on both the BFF and the auth-server clients via the
  optional `configureClient` hook on `AddApcoaFlowApiClient`, so it captures each physical send — including logins,
  refreshes, the auth handler's retry after a refused token and the retries of `ApcoaFlowResilience`. The client's time
  limits apply in the sandbox too (except that it waits out a slow sign-in); override them with `Resilience__*` env vars.
- Credentials: user-secrets id `apcoa-flow-api-tests` (shared with the live tests)
  or `ApcoaFlow__Email` / `ApcoaFlow__Password` env vars.
- User-secrets: `apcoa-flow-api-tests` (live tests + sandbox) and `apcoa-flow-mcp` (host) hold the **same
  contents** (test account + dev `Security:*` keys). When you change one, set the same value in the other.
- Dumps contain **live tokens and the password**; `out/` is gitignored and must never be committed.

### Safety — sessions can be billable

Keep casual probing **read-only**. Write (start / extend / stop) only on a parking from `FreeTestParkings`
(`src/ApcoaFlowApiClient.Tests/Live/FreeTestParkings.cs`: pre-pay shops free every day within their free window; see
"Test parkings" in `docs/API-NOTES.md`) right after a **dated 0.00 quote** for the test car for the whole time, and
only with the user's OK.

## Checking the MCP server — MCP Inspector CLI

Use the official MCP Inspector in CLI mode (`npx -y @modelcontextprotocol/inspector --cli …`, needs Node) to
check the server as a client sees it: tool list, schemas, annotations, prompts, real tool calls. Run it after any
change to tools, prompts, descriptions, parameters or auth.

**Quick check: `tools/inspector-check.sh`** (add `--live` to also call `get_vehicles` with the live tests' account).
It starts the host on a free port with throwaway dev settings, runs `tools/list --strict` (must be clean) and checks the
expected tool and prompt names and titles; offline it needs no APCOA account. **PR checks run it offline** (job
"MCP Inspector check", Inspector pinned with `INSPECTOR_VERSION`), so update its expected names when tools or prompts
change. The manual recipe below is for anything else.

Start the HTTP host with dev settings (the key and secret are throwaway dev values):

```sh
Security__AllowedApiKeys__0=dev-key \
Security__TokenSecret=dev-token-secret-at-least-32-chars-long \
dotnet run --project src/ApcoaFlowMcp   # launch profile: http://localhost:5200
```

Authenticate with the header path; build the Basic value from the live tests' user-secrets
(`ApcoaFlow:Email` / `ApcoaFlow:Password`, id `apcoa-flow-api-tests`) without printing it:

```sh
LB=$(dotnet user-secrets list --project src/ApcoaFlowApiClient.Tests | python3 -c 'import sys,base64
d=dict(l.rstrip("\n").split(" = ",1) for l in sys.stdin if " = " in l)
print(base64.b64encode((d["ApcoaFlow:Email"]+":"+d["ApcoaFlow:Password"]).encode()).decode())')
I() { npx -y @modelcontextprotocol/inspector --cli http://localhost:5200/mcp \
        --header "X-Api-Key: dev-key" --header "Authorization: Basic $LB" "$@"; }

I --method tools/list --strict          # schema portability: full report on stderr, exit 6 on errors
I --method tools/call --tool-name get_vehicles
```

- `--strict` must stay clean (empty stderr, exit 0) — `ToolSchemaTests` guards the same in unit tests.
- `--tool-arg k=v` sends numeric-looking values as JSON **numbers**; the server also accepts numbers sent as
  strings (and numbers for string parameters), but use `--tool-args-json` when you need exact types.
- A tool error shows as `"isError": true` with the plain message in `content[0].text` (prefixed by the SDK's
  "An error occurred invoking '<tool>': ") and a `tool_is_error` line. A message with **nothing** after the
  colon means an exception escaped `ToolErrors.GuardAsync` or argument binding — check the server log.
- stdio (`--method` must come **before** the server command; in Development the server reads its own
  user-secrets, id `apcoa-flow-mcp`; otherwise pass `-e ApcoaFlow__Email=… -e ApcoaFlow__Password=…`):
  `npx -y @modelcontextprotocol/inspector --cli --method tools/list -e DOTNET_ENVIRONMENT=Development dotnet run --project src/ApcoaFlowMcp -- --stdio 2>/dev/null`
- **Safety:** same as the sandbox — read tools freely; session-starting tools only on a `FreeTestParkings` parking
  with a dated 0.00 quote, with the user's OK.
- For the OAuth sign-in page and other UI, use the Inspector web UI (`npx @modelcontextprotocol/inspector`,
  transport Streamable HTTP) — see `docs/DEVELOPMENT.md`.

## Working rules

- **Review before commit.** After a change, first **summarise it** (what changed, why, tests, docs) and **ask the user
  to commit**; commit (and push) only after they say so. They review every change before it's committed.
- **A failing test is a question, not an obstacle.** When a test fails, first check whether the change broke the
  business or logical behaviour the test guards (read the test's comments and its name; for live tests the contract in
  `docs/API-NOTES.md`). Change the test only when the behaviour it guards was changed on purpose — and say so in the
  summary. Never edit a test just to make it pass.

## Keep every *.md file up to date

Every change that affects behaviour, tools, settings, tests or findings updates **all** Markdown files it touches,
in the same change — not just the obvious one. Before committing, check each of them against the change:
`README.md` (capabilities and the short known-limitations list, for users), `docs/MCP-TOOLS.md` (tool table, inputs,
outputs, examples, prompts, known limitations), `docs/CONFIGURATION.md` (settings), `docs/DEVELOPMENT.md` (tests),
`docs/AUTHENTICATION.md` (sign-in), `src/ApcoaFlowMcp/docker/README.md` (Compose guide),
`docs/API-NOTES.md` (dated findings, "Contracts guarded by live tests", "Trusted, not tested"),
`docs/OPENTELEMETRY.md` (tags, outcomes), `docs/RECON.md` (recon methods and tools), this `CLAUDE.md`, and
`.claude/skills/*/SKILL.md`. Outside this repo: the guidelines (unofficial-mcp-framework) for new patterns, and the recon repo's plan and draft skill
(`docs/skill-apcoa-parking-2.0.md`) for tool changes. A quick check: `git grep` the old names and wording across
`'*.md'`.

## Configuration conventions

When adding or changing any setting:

1. **Default in `appsettings.json`** — every key has a sensible default here.
2. **Dev overrides in `appsettings.Development.json`** — only values that differ from the default.
3. **`appsettings.Production.json`** — only values that differ from the default; omit anything that matches.
4. **`docker/docker-compose.prod.yml`** (clean, generic) and **`docker/docker-compose.synology.yml`** (prod + a `simple` console logging block for `docker logs` on the NAS) — keep a commented reference block with default values so operators can see all knobs in one place. Uncomment to override.
5. **Document in `docs/CONFIGURATION.md`** — every operator-facing setting should be described (the README stays
   user-facing: what it is, what it can do, running, hosting; technical detail goes to `docs/`).

## Live API tests = the API contract

The live tests (`[Category("LiveApi")]` in `src/ApcoaFlowApiClient.Tests`) run against the real, unofficial
APCOA Flow API with the test account (user-secrets id `apcoa-flow-api-tests`); CI runs them nightly against
the latest release.

- **Every API behaviour the code relies on needs a live test** — status codes and error codes (`403
  Unauthenticated`, `400 invalid_grant`, `404 SessionNotFound`, `400 ParkingSessionInvalidArgument`), payload
  shapes and encodings, and silent successes the tools work around (a second stop is 204). When code starts
  depending on a new behaviour: verify it with the sandbox first, add the test (in `Live/`, e.g.
  `AccountContractTests`), and add a row to "Contracts guarded by live tests" in `docs/API-NOTES.md`. A behaviour
  that can't be tested safely (needs a paid start or a one-time free period) goes under "Trusted, not tested"
  there, with the date and how it was observed.
- **Live tests never run in parallel**: every live test class carries `[NotInParallel(LiveApi.Serial)]`
  (one real account, one rate limit, one running session per plate).
- Every live test class also has `[Before(HookType.Class)]` → `LiveApi.SweepOnceAtStartAsync()`: first a
  **preflight** (the test account's e-mail and password are set and not blank — an unset GitHub secret arrives as an
  empty string; without them every class fails at once with the reason and no API call, so the run ends in seconds;
  `AccountContractTests.The_test_accounts_email_and_password_are_configured` names it in the report), then the sweep
  (ends any session left running — possibly billable — by a crashed previous run; runs once per test run, whichever
  class starts first) and `[After(HookType.Class)]` → `LiveApi.EndActiveSessionsAsync(…)`. Classes that start
  sessions also end them after every test (`[After(Test)]`).
- Use the account's **first registered vehicle** (`LiveApi.FirstRegisteredCar` — the list starts with the default car);
  never hard-code a plate or id, and don't cache account data between tests (tests must not depend on each other).
- **The test account needs two cars**, exactly one of them the default (`LiveApi.DefaultCar` / `LiveApi.SecondCar`):
  a shop's free time is per car and the price rows are the default car's prices — only a second car shows that, and
  `find_parkings` / `get_parking_details` rely on it (internally only: users can't change the API's default car —
  it's set when a car is added — so the tools never pick it for them; with several cars they ask for a plate). `AccountContractTests.The_test_account_has_two_cars_one_default_listed_first`
  fails when the second car is missing.
- Start sessions **only on a parking from `FreeTestParkings.GetAsync(api, vehicle, freeFor)`**: a saved list of
  pre-pay shop parkings free every day for their free window (found with the sandbox `free-time-candidates`). It tries
  the saved ones whose window covers `freeFor`, shortest first (the long ones stay for the tests that need them),
  checks each right then (details: still there, same name, a session can be started, not plate recognition; a dated
  0.00 quote for the whole time) and moves on when one isn't free now (marking it used up, so the run doesn't ask
  again). The caller starts right away, without its own price check. Right after a start the test calls
  `FreeTestParkings.MarkUsedUp(id)`, so later tests in the run skip it. A shop's free time is once per 4 h per
  parking and per car: a spent one (the test car parked there in the last day, from the account's history) is
  skipped with a log line, not a warning. **None free fails the test**: update the list. Keep it
  long (many parkings, several towns) so back-to-back runs never run out. Read-only tests that need a real parking
  (location-code search, distance, price rows) take one from the list too (`AnyAsync`, random): no fixed parking.
- **Warnings**: `LiveApi.Warn` shows in the run details even when the test passes. TUnit hides a passing test's
  output, so it doesn't print `::warning`: it appends to the `LIVE_API_WARNINGS` file, which the nightly workflow
  turns into annotations after the run, plus a line in the job summary (and stderr, seen only on failure or with
  `--output Detailed`). Used when a saved parking was
  renamed, is gone, can't be started any more, isn't free without a reason, or none is free — update
  `FreeTestParkings` when they appear.
- **Countries on the map**: `CountriesByZone` in `Live/FreeOptionsContractTests.cs` lists the countries with parkings
  (by time zone). A new one is a warning, a missing one fails the test: check the map and update that list (and the
  date in its comment).
- **Live tests focus on free options** and never rely on paid behaviour or a grace period (assume none: a paid start
  costs its quote). "Biedronka" is the example query for parkings that come with free time (the search contract);
  sessions start only on `FreeTestParkings`. Paid checks only by hand, with the user's OK each time.
