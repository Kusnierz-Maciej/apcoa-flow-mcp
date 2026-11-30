# Recon: finding out what the APCOA Flow API does

How to learn the unofficial API when APCOA changes it: a new app version, a new endpoint, a flow we haven't seen, or
a whole new API (the 2.0 port to "Nucleus", 2026-11). This is the playbook from that port, condensed. The research
repo it came from (`~/GitPersonal/apcoa-nucleus-recon`) is archived for recon: its raw captures stay there, and until
the 2.0 release it also holds the port plan and the 2.0 skill draft.

What the API does is in [API-NOTES.md](API-NOTES.md). This file is about **how to find out**. The workflow stays
the same as in `CLAUDE.md`: probe → dated finding in API-NOTES → code → live contract test. **The sandbox scenario is
what we keep**: anything learned here ends as a scenario that re-checks it in one command.

## Rules

- **Read-only by default.** Starting, extending and stopping sessions can be billable: only on a parking with a dated
  0.00 quote, with the user's OK (`CLAUDE.md`, "Safety"). Never pay, add payment methods, claim benefits or change
  account settings while exploring.
- **Dump every exchange**, not only the ones that look interesting: the sandbox does it by itself
  (`src/ApcoaFlow.Sandbox/out/`), and a browser capture is saved whole (below).
- **Secrets:** raw captures (HARs, dumps) hold live tokens, the password and the account's phone and e-mail. They go
  to gitignored dirs only (`src/ApcoaFlow.Sandbox/out/`, `tools/recon/captures/`, `tools/recon/work/`). Tracked files
  get findings, never raw values. Reading a live token out of a browser needs the user's OK each time.
- **Tag what you know by how you know it**, while a finding is still in progress (in notes, plans, scenario
  headers): **[static]** = read from the app's code, not seen on the wire; **[probed]** = one request by hand;
  **[wire]** = seen in the app's real traffic. API-NOTES only takes [probed] or [wire] facts, dated.
- **Probe like a user, not a load test:** ask for what a user plausibly would (price rows within 24 h, ~30 parkings,
  not all 525).
- **Never compute from display text** (labels, descriptions). Use the structured fields, map table rows by position,
  and check against a dated quote.

## Which method, in order

| | Method | Use for | Notes |
|---|---|---|---|
| 1 | **Sandbox scenario** (`src/ApcoaFlow.Sandbox`) | Anything the client can already send, or new parameters | Same handler chain as the MCP, full dumps. First choice once the request shape is known. |
| 2 | **Web app in the Chrome DevTools MCP** | A flow the app knows and we don't | `https://app.apcoaflow.com` is the Flutter web build of the same app as the phone apps, and it calls the same API. Gets request and response headers and bodies, page-load calls included. |
| 3 | **HAR exported by the user** (Safari or Chrome) | Sign-in, SMS, anything the user is doing anyway, flows that are fiddly to click | Index it with `har.py`; never load it whole. |
| 4 | **The app's code**: web `main.dart.js`, Android `libapp.so` strings | Endpoints and parameters the capture hasn't exercised; **diffing a new version** | Gives names and shapes, not behaviour. Never guess bodies from it: confirm on the wire. |
| 5 | mitmproxy as the macOS system proxy | Only if 1–4 miss something | Needs a system-wide CA and proxy. |

**Not the phone app:** the Android and iOS apps use Flutter's own TLS (BoringSSL). They ignore the system proxy and
user CAs, so a Wi-Fi proxy shows nothing. Intercepting them needs root or a jailbreak plus Frida unpinning, or a
reFlutter-patched APK. Not worth it while the web app works.

## Driving the web app (method 2)

Setup: `chrome-devtools` in the gitignored `.mcp.json` (`npx -y chrome-devtools-mcp@latest`; 1.14.0 on 2026-11-27).
It starts its own Chrome with a persistent profile (`~/.cache/chrome-devtools-mcp/`).

```json
{ "mcpServers": { "chrome-devtools": { "command": "npx", "args": ["-y", "chrome-devtools-mcp@latest"] } } }
```

- **Sign in:** `tools/chrome/login-inject.sh`. Signing in by hand in the MCP Chrome fails on the bot check
  (Cloudflare Turnstile spots the automation). The script signs in headless (password grant, no bot check) and
  writes a script that stores the refresh token the way the app does. Its header has the steps. Check it's the test
  account afterwards (My Vehicles), because the profile keeps the previous sign-in.
- **Write guard:** `tools/chrome/guard.js`, passed as `navigate_page(initScript=<its contents>)` on **every** full
  navigation or reload, sign-in included, so it's on before the app's own start-up requests (`evaluate_script` after
  the load misses them; guidelines L37). It blocks every non-GET request to `*.apcoaflow.com` (the API **and** the
  app's own origin) and `*.valuespaces.io` (the auth server), so a misclick can't start, stop, extend or pay. The one
  exception is the token endpoint (`POST auth.prd.nucleus.valuespaces.io/connect/token`): the app refreshes its token
  on every load. It patches `fetch`, XHR and form submits; **WebSocket messages and `sendBeacon` are not covered** —
  check the network list for them before clicking anything that could write. Check with
  `() => window.__guard ? 'on, blocked ' + window.__guard.blocked.length : 'off'`. In-app hash navigation keeps it.
- **Clicking:** Flutter web draws on a canvas. Use the `flt-semantics` nodes from `take_snapshot` (Flutter's
  accessibility layer; it may need its hidden "Enable accessibility" button clicked first), or click by coordinates
  from a screenshot. Typing needs real keyboard input (`type_text` / `fill`): setting a DOM input's value isn't seen
  by the app. That's why Safari automation failed, 2026-11-27.
- **Capture:** `list_network_requests` (filter to `api.nucleus`), then `get_network_request(requestFilePath,
  responseFilePath)` for **every** API request of the flow, into a gitignored dir inside the MCP's workspace root
  (`src/ApcoaFlow.Sandbox/out/…` or `tools/recon/captures/…`; paths outside the session's start dir are refused).
- **Then** write a sandbox scenario that replays the calls through the client, with a WHAT/WHY/FOUND header.

## HAR from the user (method 3)

- **Safari:** Develop → Show Web Inspector → Network, tick Preserve Log. Filter to `api.nucleus` first: the export
  takes only what's filtered. Quirks (2026-11-27): entries are **not** in time order, CORS preflights (`OPTIONS`) are
  missing, and auth headers and bodies are all there.
- **Chrome:** DevTools → Network → Preserve log → download arrow → **"Export HAR (with sensitive data)"**. The
  sanitized export drops auth headers, which hides whether a header was sent at all.
- Save as `tools/recon/captures/NNNN <flow>.har` (gitignored, numbered in capture order).
- **Manual dump** (Safari "Copy as fetch" per request, with the response pasted under each):
  `python3 -I tools/recon/web/fetchdump2har.py "<dump>" "<name>.har"`, then index it. It masks passwords in the HAR;
  mask or delete the raw dump yourself.

**Reading a HAR (Claude): never load it whole.** HARs are big (1.2 MB for 12 entries, mostly assets) and get reread.

```sh
python3 -I tools/recon/web/har.py index tools/recon/captures/*.har        # <name>.index.jsonl next to each
grep '"ep":"/api/v1/sessions"' tools/recon/captures/*.index.jsonl         # most questions end here
python3 -I tools/recon/web/har.py show "tools/recon/captures/<file>.har" 6                # one whole entry
python3 -I tools/recon/web/har.py show "tools/recon/captures/<file>.har" 6 headers
python3 -I tools/recon/web/har.py show "tools/recon/captures/<file>.har" 6 res token.accessTokenExpiresIn  # one field
```

Index line 1 is `meta` (hosts, time range, endpoint → status counts). Every other line is one API call, in time
order: `n` (the number `show` takes), `ep` (path with ids as `{id}`), `status`, `err`, `auth`, `hdr`, body shapes
(`req` / `res`), `trace`. It's unredacted by default (test account, gitignored dir). `--redact` hides secrets.
`summarize.py <har>` prints a redacted Markdown digest, for when a capture has to be quoted somewhere tracked.

## Reading the app's code (method 4)

### Web build (`main.dart.js`)

The whole web app is one dart2js file (8.5 MB for 26.12.1, build 2080511414). `version.json` next to it gives the
version and build. Plain `curl` sometimes works and sometimes Cloudflare blocks it; you can always fall back to
fetching it **inside a logged-in tab** of the Chrome MCP:

- Try first: `curl -s -o tools/recon/work/web/<ver>/main.dart.js https://app.apcoaflow.com/main.dart.js` (worked on
  2026-11-29: 8.5 MB, build 2080511414; blocked on 2026-11-27). Check the size and `version.json`.
- Fallback, Chrome MCP: load the app, then `get_network_request(responseFilePath=…)` on the `main.dart.js` request.
- Safari (the way it was done on 2026-11-27): Develop ▸ "Allow JavaScript from Apple Events", then
  `tools/recon/safari/sjs.sh '<js>'`: fetch `/main.dart.js` into a window variable, then read it back in slices
  of about 1 MB, into `tools/recon/work/web/<version>/`.
- UI texts sit in per-language maps (`"key",A.b("text")`, long ones as `u.<id>` constants); search them for words,
  then `ctx.py` on the key to find the screen that uses it. A key found only in the maps is never shown.

```sh
python3 -I tools/recon/web/endpoints.py tools/recon/work/web/<ver>/main.dart.js > tools/recon/work/web/<ver>/endpoints.json
python3 -I tools/recon/web/ctx.py tools/recon/work/web/<ver>/main.dart.js '"priceOptions"' 600 300   # code around a literal
```

`endpoints.py` matches the minified names of build 26.12.1. After a new build, check that a known call
(`/api/v1/sessions`) is still found; if not, look at one call with `ctx.py` and adjust the regexes. Use `ctx.py`, not
grep: grep prints the whole multi-megabyte line. Hidden parameters come from here: `priceOptions` (one dated price
row per hour, 2026-11-28) and which screen sends which values.

Baseline: [`tools/recon/extract/web-26.12.1/`](../tools/recon/extract/web-26.12.1/) (`endpoints.json`,
`version.json`, and `endpoints.md`, the readable catalogue of all 122 calls).

### Android build (`libapp.so`)

The Android id is `com.europark.mobilparkering` (the former Europark app, rebranded). All the logic is Dart, compiled
AOT into `lib/<abi>/libapp.so`. **jadx shows only the Android shell and plugins, not the API code**, so it isn't part
of the pipeline.

```sh
brew install apkeep                      # strings and unzip come with macOS
tools/recon/fetch-apk.sh                 # list versions on APKPure
tools/recon/fetch-apk.sh <ver>           # → tools/recon/work/<ver>/ (XAPK + splits, gitignored)
tools/recon/extract.sh <ver>             # → tools/recon/extract/<ver>/*.txt (committed, diffable)
```

Stable anchors: class names and string order **change with every build**, so never reference those. Use these:

| What | Anchor | Where |
|---|---|---|
| API paths | literal `/api/v1/...` | `endpoints.txt` |
| Request / response models | freezed `toString` prefix, e.g. `StartParkingRequest(spaceId: ` | `models.txt`; field fragments `, licensePlate: ` in `fields.txt` |
| Source layout | `package:apcoa_flow/src/...` | `dartfiles.txt` |
| Hosts, headers, Turnstile sitekey | `api.nucleus.apcoaflow.com`, `X-Timezone-Offset`, `0x4AAAA…` | `hosts.txt`, `headers.txt`, `turnstile-sitekeys.txt` |

Key Dart files to open first (26.12.1): `src/bff_api/bff_api.dart` (all API calls), `src/auth/data/auth_client.dart`
(sign-in, refresh), `src/main/config/{config,constants,remote_config}.dart`, `src/common/utils/{env,network_helper}.dart`,
`src/sessions/state/sessions_cubit.dart`, `src/search_space/…`, `src/space_details/…`, `src/vehicles/…`.

`strings` notes: only one-byte strings come out (most UTF-16 ones, e.g. Polish translations, are missed). Some
strings carry a trailing `r` (a snapshot artefact; `extract.sh` strips only `/r`, so check any path ending in `r`).
Strings aren't grouped by class: `models.txt` gives class + first field, and `fields.txt` lists all field names.

**Deeper (not done yet):** [Blutter](https://github.com/worawit/blutter) recovers Dart classes, fields and JSON keys,
but it needs an **arm64** `libapp.so`. APKPure and apkcube serve only armeabi-v7a (`-o arch=arm64-v8a` returns the
same file). Get arm64 from a 64-bit phone (`adb shell pm path com.europark.mobilparkering`, then pull
`split_config.arm64_v8a.apk`) or with `apkeep -d google-play` and an AAS token.

Baseline: [`tools/recon/extract/26.12.1/`](../tools/recon/extract/26.12.1/) (libapp.so sha256 in `libapp.sha256`).

## A new app version

When the app or the web app reports a new version (the side menu shows "App version …"):

1. **Diff the code.** Web: dump `main.dart.js` and `version.json`, run `endpoints.py`, and
   `diff tools/recon/extract/web-<old>/endpoints.json …/web-<new>/endpoints.json`. Android: `fetch-apk.sh <ver> &&
   extract.sh <ver> && diff -r tools/recon/extract/<old> tools/recon/extract/<new>`. Commit the new baseline.
2. **Map the diff to the tools.** For each MCP tool, list the endpoints, fields and headers it uses
   (`src/ApcoaFlowApiClient/Api/IApcoaFlowApi.cs`, `ApcoaFlowEndpoints.cs`). Is anything removed, renamed or newly
   required? Auth comes first: if sign-in breaks, nothing else matters.
3. **Run the live contract tests** and the read-only scenarios (`account`, `find-parkings`, `quotes`,
   `parking-pricing`, `countries`). A failing contract test says which behaviour changed. Don't edit it to pass.
4. **Capture any changed flow** in the web app (method 2) and replay it as a scenario.
5. Update `x-user-agent` (`Flow <version> (Web)`) once the client matches the new build, then update API-NOTES (dated)
   and the contract tests.

For a **whole new API** (like the 2.0 port), follow the framework's migration guideline
(`unofficial-mcp-framework/guidelines/16-api-migration.md`): requirements per tool, then a port plan with dated
decisions and milestones, contract tests before the release, and newest-first handoff notes.

## Free test parkings

Tests that start sessions use only a saved `FreeTestParkings` parking with a dated 0.00 quote ("Test parkings" in
API-NOTES). When a live run warns that a saved one changed or none was free, run
`dotnet run --project src/ApcoaFlow.Sandbox -- free-time-candidates`. It scans the Polish parkings by name (shops,
shopping centres, churches, cemeteries; `SANDBOX_NAME_REGEX`), quotes the ones a session can be started on, and
checks the free ones at next week's Monday 03:25 (the nightly run), Wednesday 14:00 and Saturday 10:00. Save only
lines without `NOT EVERY DAY` / `POST-PAY`; `investigate-parking` (`SANDBOX_PARKING_ID`) shows one candidate in full.
