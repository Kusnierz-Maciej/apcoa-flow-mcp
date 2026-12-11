# APCOA Flow API notes

The unofficial API this server uses, as the APCOA Flow app 26.12.1 (web app `https://app.apcoaflow.com` and the
mobile apps) talks to it. Everything here was observed on the wire; dates say when. The client is
`src/ApcoaFlowApiClient`; the sandbox (`src/ApcoaFlow.Sandbox`, see `CLAUDE.md`) re-checks any of it in one command.

The API calls a parking a **space** (`spaceId`, `spaces/{id}`, `spaceName`); this file keeps the API's word.
Everywhere else (tools, docs, tests, sandbox) it's a **parking**.

## Hosts

| Host | Role |
|---|---|
| `https://api.nucleus.apcoaflow.com` | The REST API, everything under `/api/v1/…`. ASP.NET Core behind Azure Front Door and Cloudflare; `x-trace-id` response header. |
| `https://auth.prd.nucleus.valuespaces.io` | The OAuth server (OpenIddict): `/connect/token` for sign-in and token refresh. |

Headers the app sends on every API call, and so does the client: `Authorization: Bearer <access token>`,
`x-user-agent: Flow 26.12.1 (Web)`, `Accept-Language: en`, `X-Timezone-Offset: <minutes>` (the app sends the
device's offset, 60 in Polish winter; this client sends 0, UTC. It changes nothing in the answers, 2026-11-28, nor
which day "Max day price" covers, 2026-11-29). `sessions/startParking` also carries `idempotency-key: <uuid>`.

## Sign-in

- **Password grant** (2026-11-27): `POST {auth}/connect/token`, form `grant_type=password`, `username` = the
  account e-mail (what this server uses) or the phone number in E.164 (`+48…`), `password`,
  `client_id=flownextapp.prd.nucleus.valuespaces.io`, `scope=offline_access`. No client secret, no bot check on
  this path. → `200 {access_token, token_type: "Bearer", expires_in: 3600, refresh_token}`.
  - Slow: **~7–8 s** server-side. **The first sign-in after a long pause can take about a minute**: 71 s (2026-11-27,
    first ever), 54 s (2026-11-29, 17 h after the previous sandbox sign-in), 68.7 s (2026-12-11, after 12 days; 0.37 s of it
    DNS + connect + TLS), but 11.5 s once after 23 h. Not only new accounts; the cause (per account or the whole
    server) is unknown, and so is whether a new sign-in would be faster than the stuck one. How the client copes:
    "Timeouts and retries".
  - Wrong e-mail or password: `400 {"error":"invalid_grant","error_description":"The username/password couple is invalid."}`.
  - E-mail sign-in was only seen on accounts whose e-mail is verified (`users/profile` → `email.status: "approved"`,
    `loginMethods` includes `email`).
- **Refresh grant**: same endpoint, `grant_type=refresh_token&refresh_token=…&client_id=…` → ~0.15 s, a new 1 h
  access token and a **rotated** refresh token; the old refresh token was still accepted right after (so a refresh can
  be retried). Its lifetime
  is unknown, so the client signs in again whenever a refresh fails.
- **Access token**: RS256 JWT (`typ at+jwt`), 1 h. The refresh token is encrypted (opaque).
- **No, invalid or expired token on the API**: `403 {"code":"Unauthenticated","message":"An error has occurred."}`
  (not 401, no `WWW-Authenticate`). An expired token was checked 2026-11-27 (sandbox `expired-token`): still 200 at
  59.5 min, this 403 at 65 min. The client renews the token before expiry anyway, and on this 403 renews and retries
  once; it treats 401 the same, defensively.

## Errors

Business errors are `{"code": "...", "message": "..."}`; validation errors are ASP.NET ProblemDetails
(`{type, title, status, errors}`).

| Code | Status | When |
|---|---|---|
| `Unauthenticated` | 403 | No or invalid bearer token. |
| `ParkingSessionInvalidArgument` | 400 | A second start for a plate that has a running session ("The session for the same license plate has already been started."); extending a stopped session ("Only planned or active sessions can be extended."). |
| `SessionNotFound` | 404 | Stopping an unknown session id; `sessionsHistory/{id}` of a running post-pay session. |
| `NotFound` | 404 | Generic (e.g. `users/features/{id}` with an unknown id). |

## Timeouts and retries

Measured 2026-12-11 (sandbox `timings`: 243 exchanges, plus ~2,700 recorded since 2026-11-27; no 429 or 5xx in any):

| Call | Typical | Slowest |
|---|---|---|
| Most reads | 0.1–0.2 s | 0.8 s |
| `prices`, `spaces/{id}` | 0.5–0.6 s | 1.9 s |
| `spaces/{id}` with `priceOptions` 1–23 | 1.9 s | 3.5 s |
| Refresh grant | 0.2 s | 0.24 s |
| Password grant | 7–8 s | 71 s (see "Sign-in") |
| `prices/lengthOfStayPresets` (not used by the server) | > 20 s | — |

Starts, extensions and stops weren't timed. What the client does (`ApcoaFlowResilience`, settings `Resilience__*` in
[CONFIGURATION.md](CONFIGURATION.md#timeouts-and-retries)):

| Request | In all | One attempt | Retried |
|---|---|---|---|
| Reads (`GET`) | 10 s | 4.5 s | twice |
| Stop | 10 s | 4.5 s | once: a second stop is 204 again |
| Start, extension | 10 s | 10 s | only when the connection was never made: a repeat could charge twice |
| Refresh grant | 5 s | 2 s | once, then a password grant |
| Password grant | 100 s | — | a second one starts **next to** it after 30 s; the first answer counts |

- Retried: connection errors, timeouts, 408 and 5xx. Never 429 or 403; `Retry-After` is ignored (it would break the limit).
- The 10 s include waiting for the client's own rate limit, but not a sign-in the request needs first.
- **Sign-in runs in the background**, one per account: a call waits up to 20 s for it, then fails with "try again in a
  minute" while the sign-in goes on. The OAuth sign-in page waits for the whole sign-in, and its token is kept for the
  first call.
- **A start, extension or stop that was sent but not answered** (or answered 5xx) is checked against `sessions` before
  anything is reported, and is never repeated blindly. Whether the API honours `idempotency-key` on a repeated start
  is unknown, so it isn't relied on.

## Account

- `GET /api/v1/users/profile` → `{userId, firstName, lastName, phoneNumber, email: {address, status} | null,
  loginMethods, preferredLanguage, isMarketingOptIn, isTelematicsOptIn, termsToAccept: [{termsId, title,
  description, versionId, language, content, required, category}]}`.
- `GET /api/v1/vehicles` → `[{id, countryCode, licensePlate, description, isDefault, isAnprAutoPaymentEnabled,
  validUntil, companyName, …}]`. `id` is the `licensePlateId` that prices and starts take. **Plates come without
  spaces** (`"ABC12345"`); `description` is the user's own label.
- `GET /api/v1/paymentMethods[?spaceId=]` → `[{id, type, identifier: "****1234", expiration, status, isDefault, psp:
  "stripe", flow, requiredAction, availability}]`. `flow: "saved"` methods are charged without any interaction;
  there's also a pseudo-method `{id: "hosted-checkout", type: "unknown", flow: "hostedCheckout"}` (an interactive
  payment page). With `spaceId`, only what that space accepts.

## Spaces

Parking places are **spaces**, with GUID ids. There's no offline dataset: the app finds spaces with these calls.

- `GET /api/v1/search?query&latitude&longitude&size&isParking&isCharging` → `{spaces, chargers, places}`.
  - Space hits: `{id, name, tariffCode, coordinates: {latitude, longitude}, address: {displayValue}, distance,
    parkingIconUrl, countryCode, isUserCountry}`. `tariffCode` is the space's **location code** (what users type);
    searching for it returns exactly that space.
  - With a position: nearest first, `distance` in **km**; 20 hits by default, `size=50` gave 30 (2026-11-27).
  - Without a position: arbitrary order, and **parkings that aren't on the map**: other ids than with a position, no
    coordinates and no address (in the hit and in their details), though they quote. With a position every hit is a
    mapped parking with an address (pinned by `FreeOptionsContractTests`). So the server always searches with a
    position (the user's, else an anchor in the middle of Poland — it only orders the hits: "Tromsø", "Aalborg",
    "Newcastle" give the same parkings from there as from a local position, 2026-11-28).
  - `places` are geocoded streets/towns, not spaces.
- `GET /api/v1/spaces/getByBoundingBox?NELatitude&NELongitude&SWLatitude&SWLongitude&Zoom` → map pins `[{id, name,
  coordinates, parkingType: "startStop" | "anpr", chargingType, mapPinImage, geoBorder, isMunicipality}]`
  (`[]` for an empty view, 500 without parameters). `Zoom` changes nothing and there's no cap: the whole of Poland
  returns all 525 pins (2026-11-27), a Europe-wide box all 5,642 (2026-12-11: PL, SE, NO, DK, GB, IT, AT, DE, IE — pinned
  by a live test; 3 pins have wrong, at-sea coordinates).
  - **`geoBorder`** is the space's outline, when it has one (78 of 525 Polish spaces, 2026-11-27):
    `{coordinates: [{latitude, longitude}, …], color: null}`, a closed ring (last point = first). Only these pins
    carry it; search hits and space details don't.
- `GET /api/v1/spaces/{spaceId}` → `{id, name, tariffCode, maxDuration, defaultLengthOfStayInMinutes, coordinates,
  address, parkingOverview: [{title, imageUrl}], sessionsStartAutomatically, prices: [{sectionName, prices: [{label,
  price}], description}], allowedPSPs, hasLengthOfStayPreset, ctaButtonType: "startParking", isMunicipality,
  countryCode, disclaimer, canStartCharging, hasAvailableContracts, hasPrebooking, hasFlexiPermits, …}`.
  - **Tariff table** (`prices`): the readable rows. The plain call gives hours 1, 2 and 24: "Up to 1 hour", "Up to 2
    hours" (dated: a stay of that length starting now) and "Max day price" (hour 24, below). Prices are "<CUR> 0.00"
    in the parking's currency: PLN, EUR, SEK, NOK, DKK, GBP (sandbox `countries`); labels are English everywhere,
    `description` (the operator's rules) is in the local language. A UK and an Irish parking had no rows at all (quotes work). Most
    non-Polish parkings quote `prepaymentMode: "none"` (charged at the end); `allowedPSPs` vary (`stripe`; Norway also
    `vipps`, `nets`; UK and Ireland `nmi`). The rows for hours 1, 2 and 24 are shown to the user as the server wrote them (label
    and price), like the app does.
  - **`priceOptions`** (2026-11-28, from the app code; sandbox `parking-pricing`): whole hours, repeated
    (`?priceOptions=1&priceOptions=2…`), replace the rows with one "Up to N hours" row per hour asked — the dated price
    curve, e.g. Przy Ratuszu at night +0.40/h until 08:00 then +1.30/h; Ostrów on Saturday 00:08 free up to 5 h, 3.00
    at 6 h. With 24 hours the last row becomes "Max day price". Rows come in the asked order, duplicates merged, hours
    the tariff doesn't sell (the longest) left out; `true`/words, `1,2,3`, `1.5` → 400; `0` → empty table. Labels are
    display text: `TariffTable.Read` maps rows by position. The web app's details screen sends no `priceOptions`; its
    duration picker quotes every change (recon `docs/captures/0011`). Probes stay within 24 hours (user, 2026-11-28).
  - **Whose prices**: the rows carry no plate, but they're **the account's default car's prices**, spent free time
    included (2026-11-29: right after a free session at Biedronka Inowrocław its "Up to 1 hour" went 0.00 → 3.00 with
    ABC12345 the only car; once a second car, DEF56789, was added as the default, the row was 0.00 again while
    ABC12345's quote stayed 3.00). A shop's free time is once per 4 h **per parking and per car**: DEF56789 quoted 0.00
    at the three Biedronkas ABC12345 had used; another Biedronka stayed free for both. A deduction from the rows still
    gets one verifying quote for the car being parked. **Users can't choose the default car** [static, app 26.12.1
    web + Android]: `isDefault` is only a field of `POST vehicles/create`; `PUT vehicles/{id}` takes `countryCode,
    licensePlate, description`, and there's no `vehicles/setDefault` (payment methods and billing addresses have one).
    So the tools never pick the default car for the user: the free time is for the account's only car or the plate
    given; the default car only saves quotes when it's the plate given.
  - **Hour 24, "Max day price"**: the **most the current UTC day costs** at that day's prices, not a dated 24 h stay
    (so just after local midnight in Europe it still shows the previous local day's). **A day cap counts 24 h from the
    start**, not a calendar day (2026-11-30, sandbox `day-max`, 30 parkings in PL, NO, SE, DK, AT): capped parkings
    (Chorzów 30, Tromsø NOK 252, Kraków Fabryczna 52, …) stay at the cap past local and UTC midnight up to 23 h, and
    the 24 h quote = the cap; uncapped ones (airports, stations, every Biedronka) show 24 × the hourly rate = the 24 h
    quote.
    So hour 24 = what a 24 h stay from now costs on 26 of 30; not on day-dependent tariffs: daytime street zones add
    the next morning's paid hours (SPP Czarny Dunajec day max 22.00, 24 h 23.00), night rates (Odense Odinsbrygge
    354.20 vs 338.80), weekend-only charging (Ostrów). Pricing uses hours 1–23 for the free window and the longest stay
    at the same price (one verifying quote each); a run to 23 h is checked for 24 h first (a second quote only when
    24 h costs more), never read off hour 24.
  - **Seen across 45 sampled parkings**: `parkingOverview` titles "Open" and "AutoPay" (plate recognition,
    `sessionsStartAutomatically: true`); `ctaButtonType: "none"` where sessions can't be started (e.g. Lidl Poznań ul.
    Fabryczna 23: "1.5 h free without starting a session"); season tickets on 18; some pins answer
    `404 {"code":"FaTariffNotFound","message":"No tariff available…"}`. Biedronka spaces:
    `defaultLengthOfStayInMinutes: 90` (= their free window) and `maxDuration: 43200` (**minutes**: 30 days; quotes
    don't enforce it, a 31-day quote still comes back).

## Prices

Amounts are strings: `"PLN 5.00"` (currency, space, invariant decimal); large amounts have a thousands separator:
`"PLN 2,698.00"`.

- **Quote a start**: `GET /api/v1/prices?SpaceId&LicensePlateId&Duration&StartDate` (what the app sends; `StartDate`
  UTC with milliseconds). **`Duration` is in seconds.** → `{priceItems, priceDetailItems, totalPrice,
  promocode, priceRequestIdentifier, startDate, endDate, requiresPrepayment, prepaymentMode: "autoCharge" | "none",
  prepaymentMethod: {paymentMethodId, maskedIdentifier, flow}, hostedCheckoutAllowed, …}`.
  - The quote already includes whatever the space gives this plate: Biedronka's free 1.5 h (once per 4 h per space)
    shows as PLN 0.00 for up to 90 min and as the full price once used. Quotes right after a session can lag for a
    minute.
  - A 1-minute quote usually costs the same as 15 minutes (minimum charge). Quotes list a "Convenience fee" line.
  - **A future `StartDate` is honoured** (2026-11-29, sandbox `investigate-parking`): a 1-hour quote starting next
    Saturday 10:00 at Ostrów is PLN 3.00 (its rules: paid Saturday 06–15), every other day 0.00; church and cemetery
    parkings quote 0.00 on Sunday, 3–4 PLN on weekdays at 10:00 — as their rules text says. So prices by
    weekday can be read with dated quotes; there's no weekday tariff table (only the rules text, local language,
    never parsed). The server doesn't need it: it starts sessions now, and a dated quote for the whole stay already
    covers a change of day (Ostrów, Friday evening, 12 h: 5.00).
  - **A post-pay quote of 0.00 was the real bill; the rules text was wrong** (2026-11-29): Parafia Gdańsk ul.
    Wawelska 21 (`prepaymentMode: none`) quotes 0.00 for every stay on every day, while its rules say "15 minut za
    darmo… 3 PLN za każdą następną rozpoczętą godzinę". A real 30-min session (sandbox `postpay-session`, DEF56789,
    Sunday 19:51–20:21 local) was **billed PLN 0.00** (Cost 0.00, convenience fee 0.00, `paid`, `billed` right at the
    end). With Czarny Dunajec (quoted 1.00, billed 0.00 after 19 s, 2026-11-27), post-pay bills have so far matched or
    stayed below the quote. One parking, one run: still no live contract (it'd need a paid start each time).
  - **Post-pay prices come from the same quote, and other post-pay parkings quote their rules** (2026-11-29, sandbox
    `investigate-parking`): Katowice ul. Sobieskiego 23 quotes 5.00 up to 1 h, then +6.00 per started hour (11, 17,
    23 PLN) on every day, exactly as its rules say, and its price rows match (`maxDuration: 1440`); SPP Czarny
    Dunajec quotes 1.00 for 1 h on weekdays and Saturday at 10:00, 0.00 at 22:00 and on Sunday (a town's paid zone;
    `maxDuration: 1762` that day, 1440 on 2026-11-27). So Wawelska's 0.00 is that parking's own data, not a post-pay
    gap. **The web app has no other price source** (Chrome, guard on, Wawelska): details rows, the duration
    picker's total, "Price details" and the confirm screen all show the same `prices` quote, PLN 0.00. A post-pay
    quote differs from a pre-pay one only in `requiresPrepayment: false`, `prepaymentMode: "none"`,
    `prepaymentMethod: null` (`canSelectEndDate: false` and null dates are on pre-pay quotes too); the space details
    carry no pre/post-pay flag. The app's confirm screen picks its disclaimer from `requiresPrepayment`: pre-pay
    "…charged… before your parking starts… no refund if you end it early", post-pay only "I agree to be charged the
    total amount using the selected payment method" [static, app 26.12.1 web; Wawelska on screen].
  - Biedronka Opole on 2026-11-27: 1–90 min PLN 0.00, 91 min 2.00, 4 h 10.00, 24 h 90.00. Ostrów (Friday evening):
    up to 4 h PLN 0.00, 12 h 5.00 (crosses Saturday 06–15).
  - **Promo codes**: `Promocode=<code>` on the quote (and `promoCode` on start/extend). An unknown code is
    **silently ignored**: same price, `promocode: null`, no error. A real code hasn't been seen yet.
- `GET /api/v1/prices/lengthOfStayPresets?spaceId&licensePlateId&startDate` (the app's duration presets) didn't
  answer within 20–30 s twice: not used.
- **Automatic payment at plate-recognition (ANPR) parkings** (2026-11-28, app code + read-only probe, not used):
  `GET /api/v1/users/settings` → `{autoPayment: {maxAmount, currency, displayAmount} | null}` — the app's "ANPR
  automatic payment limit", set with `PUT users/updateAutoPaymentLimitSetting {maxAmount, currency}`; per vehicle
  `isAnprAutoPaymentEnabled` / `canEditANPR` ("ANPR automatic payment" toggle). It caps what APCOA charges
  automatically for sessions that camera parkings start and end by themselves; the app shows it only on Settings and
  the vehicle card, never in the start or extend flow. It doesn't apply to sessions started or extended through this
  server (explicit, quoted, confirmed — and the start tools refuse plate-recognition parkings), so the server ignores
  it (user's decision). Test account: `autoPayment: null`, auto-payment off.
- `GET /api/v1/benefits` → `[]` on both accounts so far (vouchers, subscriptions, contracts live here).
- **Quote an extension**: `GET /api/v1/prices/updatedPrice?sessionId&duration` (seconds to add) → the same shape,
  with the new `endDate`. This is exactly what the web app does (2026-11-28, Chrome, a free Ostrów session): "EXTEND
  TIME" opens the start picker at the session's end, and once the clicks settle it sends one `updatedPrice` with
  the seconds added (+25 h 30 min → `duration=91800`), shows `totalPrice` and the new end, and confirms with CHANGE.
  The app never searches for a longer stay at the same price; the server's same-price stretch is its own addition,
  every candidate priced with this same call.

## Sessions

- **Start**: `POST /api/v1/sessions/startParking {spaceId, licensePlateId, startDate, endDate, paymentMethodId,
  paymentChoice: null, extendedSessionId: null, promoCode: null, priceRequestIdentifier: null, tariffPeriodId: null,
  companyBillingAddressId: null, isPreBooked: false}` + `idempotency-key`. `paymentMethodId` is needed even for a
  free start (the app sends the default method). Two answers seen (2026-11-27):
  - free starts and a post-pay saved-card start: `200 {id, status: null, pendingId: null, clientSecret: null, …}` —
    running at once;
  - a **paid pre-pay** start with a saved card: `200 {id: null, pendingId}` — processed **asynchronously**. Poll
    `GET /api/v1/sessions/pending/{pendingId}` → `{status, sessionId, failureReason}`; it said
    `{"status":"completed","sessionId":…}` within seconds. The session runs (and is charged) even if you never poll.
  - A `clientSecret` would mean the card payment needs an interactive step (Stripe / 3-D Secure); not seen yet.
- **Running sessions**: `GET /api/v1/sessions` → `[{id, type: "Parking", status: "active", startDate, endDate,
  sessionCanBeStopped, sessionCanBeExtended, space: {id, name, tariffCode, countryCode, …}, vehicle: {id,
  licensePlate, …}, details: [{title: "Total", subTitle: "0", footer: "PLN"}], extensionType: "flexible", promoCode,
  canApplyPromoCode, paymentFlow: "prePay" | "postPay"}]`; `[]` when none. There is no `GET sessions/{id}` (404).
  [static, app 26.12.1 web, 2026-11-29] `endDate` may be **null** (a session with no end: plate recognition, or a
  pay-on-exit parking — not supported, see PAY-ON-EXIT-FINDINGS.md); the tools then tell the user to remember to end it. `extensionType` is one of `none`,
  `preset`, `flexible`, `flexibleExtensionOnly`; also `paymentAuthorizedAmount` (string, a card hold?) and
  `requiresPrepayment` — the app reads both but shows neither (its "Pre-auth amount summary" text is never used).
- **Pay on exit** (`ctaButtonType: "pay"`, 27 GB barrier car parks): **not supported** — everything known, the
  unknowns and the removed code are in [`PAY-ON-EXIT-FINDINGS.md`](PAY-ON-EXIT-FINDINGS.md) (2026-11-29). The start
  tools start only `ctaButtonType: "startParking"` and refuse every other kind.
- **Time limit** the app shows anywhere: `maxDuration` ("Maximum parking duration in days: N", "Parking time exceeds max minutes for this
  tariff"). Cost limit: none for sessions started by hand — the only one is the ANPR automatic-payment maximum
  (`users/settings`, see "Prices").
- **Extend**: `POST /api/v1/sessions/updateParkingDuration {sessionId, newEnd, paymentMethodId, promoCode}`; the
  same session continues with the new end. A **free** extension answers 200 with an empty body; a **paid** one (pre-pay,
  2026-11-27) answers `200 {"status":"awaitingPayment","pendingId":…,"failureReason":null}` — processed
  asynchronously like a paid start; the new end showed in `sessions` within seconds. The server reports "Extended"
  only once the new end shows.
- **Stop**: `POST /api/v1/sessions/stopParking/{id}` → **204**. Stopping it again is 204 too (silent); an unknown id
  is `404 SessionNotFound`.
- Post-pay sessions stopped after 17–19 s were billed PLN 0.00 although quoted PLN 1.00 and 5.00 (two operators,
  2026-11-27). **Nothing relies on this**: assume there is no grace period — a paid start costs its quote. Pre-pay
  sessions are charged at start and **not refunded** on an early stop.
- **A post-pay session ends by itself at its planned end** (2026-11-29, Wawelska, sandbox `postpay-session`): it
  was in `sessions` until 19:20:45 and gone at 19:21:46 (planned 19:21:27 UTC); history then said `billed`, end =
  the planned end, PLN 0.00, at once. While running: `paymentFlow: "postPay"`, `extensionType: "flexible"`, can be
  stopped and extended, details "Total 0 PLN", history 404 throughout; `updatedPrice` for +15 min said PLN 0.00. So a
  post-pay session has a real end like a pre-pay one: it doesn't run on until stopped. **A 0.00 quote is trusted
  whenever the session gets an end time** (every start sends `endDate`), pre-pay or post-pay, so the free tools need
  no post-pay guard (user, 2026-11-29). Only a session **without** an end time (pay on exit, see PAY-ON-EXIT-FINDINGS.md) can't be priced
  up front: what it costs depends on when it's stopped.

## History

- `GET /api/v1/sessionsHistory?page=1&size=8` → newest first, `[{id, spaceName, type: "parking", endDate,
  totalPrice, paymentStatus: "paid", licensePlate, state: "billed", subType, permitDeduction}]`.
- `GET /api/v1/sessionsHistory/{id}` → `{id, type, spaceName, spaceId, tariffCode, receiptUrls, paymentMethod:
  {paymentId, type, identifier}, startDate, endDate, status, licensePlate, priceItems, totalPrice, promoCode,
  isReceiptManagedExternally, receiptType, isSessionActive, state: "active" | "billed", userOwesNothing}`.
  - Works for a running pre-pay session (`isSessionActive: true`); a running **post-pay** one is `404 SessionNotFound`.
  - `endDate` is the real stop time for post-pay, but stays the **planned** end for pre-pay even after an early stop.

## Seen, not used

The app knows many more endpoints than the server calls. All 122 calls of the web build 26.12.1 are listed, with
their parameters, body keys and response keys as read from the code (**[static]**: not all seen on the wire), in
[`tools/recon/extract/web-26.12.1/endpoints.md`](../tools/recon/extract/web-26.12.1/endpoints.md). How to refresh
it for a new version: [RECON.md](RECON.md). Candidates for future tools:

| Area | Endpoints | Known so far |
|---|---|---|
| Duration presets | `prices/lengthOfStayPresets?spaceId&licensePlateId[&startDate]` (or `sessionId`) → `{presetItems, allowedPSPs}` | Never answered (20–30 s, several tries, 2026-11-27/28) on parkings with `hasLengthOfStayPreset: false`, which is all we tried. Try one with `true`. |
| Promo codes | `sessions/applyPromoCode/{sessionId}` `{promoCode}` → `{claimed…}` | [static] only. |
| EV charging | `evChargers/{spaceId}?licensePlateId&paymentChoice&promoCode`, `sessions/startCharging`, `sessions/stopCharging/{id}` | [static] only; details carry `canStartCharging`. |
| Passes, vouchers, subscriptions | `benefits…` (claim / cancel / list), `subscriptionsHistory` | `benefits` and `subscriptionsHistory` → `[]` on the test accounts (2026-11-27). |
| Pre-booking | `prices/preBooking`, `benefits/claimPreBooking` | `prices/preBooking` with a quote's query → `400 ValidationError` (2026-11-28); details carry `hasPrebooking`. |
| Receipts | `receipts/resendItrust`; history detail `receiptUrls` | [static] only. |
| Vehicles | `vehicles/create`, `validateLicensePlate`, `updateDescription/{id}`, `DELETE vehicles/{id}` | [static] only. |
| Notifications | `users/notificationsSetting`, `users/updateNotificationsSetting` | [static] only. |
| Anonymous scan & pay | `startAnonymousParking`, `extendAnonymousParking`, … | Out of scope (no account; Turnstile-protected). |

## Test parkings

Tests focus on **free options**; no test relies on paid behaviour or a grace period. Write tests (start / extend /
stop) only on a parking from **`FreeTestParkings`** (`src/ApcoaFlowApiClient.Tests/Live/FreeTestParkings.cs`) right
after a **dated** quote for the test car says 0.00 for the whole time, and end the session within minutes.

- The saved list: **pre-pay shop parkings, free every day** for their free window (Biedronka: the first 1 or 1.5 h,
  "Darmowa sesja parkowania dostępna co 4 godziny" — once per 4 h per parking). Several towns, so back-to-back runs
  never run out. Found with the sandbox `free-time-candidates` (2026-11-29, Sunday 17:00: of 149 PL parkings
  matching shops, shopping centres, churches and cemeteries, 128 pre-pay Biedronkas were free now and at next week's
  Monday 03:25, Wednesday 14:00 and Saturday 10:00; 32 saved: 3 × 60 min, 120, 180, 240 min and 26 × 90 min in
  different towns).
- Not saved: parkings free only **on some days or hours** (church and cemetery parkings are free on Sundays and at
  night, paid on weekdays; Ostrów Wlkp. III is paid on Saturday 06–15) — the nightly run is at 03:25 Europe/Warsaw
  every day — and **post-pay** parkings. Their 0.00 quote is trusted (a session with an end time ends by itself and
  is billed as quoted: Wawelska 2026-11-29, see "Sessions"), but the list stays pre-pay by choice: one paid probe so
  far, and a pre-pay 0.00 is charged at the start, so nothing is left to the end.
- `FreeTestParkings.GetAsync(api, vehicle, freeFor)` tries the saved ones whose window covers `freeFor`, shortest
  first; checks details (still there, same name, `ctaButtonType: startParking`, not `sessionsStartAutomatically`)
  and the dated quote; skips one used earlier in the run (`MarkUsedUp`) or whose free time the test car has spent (it
  parked there in the last day, from the history: parking name + plate; the price rows can't tell, they show the
  default car's prices); warns about any other change and **fails when none is free** — refresh the list then.
- Read-only tests that need a real parking take a random saved one (`FreeTestParkings.AnyAsync`): no fixed parking.

## Contracts guarded by live tests

Every API behaviour the server relies on has a live test (`[Category("LiveApi")]` in `src/ApcoaFlowApiClient.Tests`,
run nightly). When code starts depending on a new behaviour, check it with the sandbox, add the test, and add a row
here.

| Behaviour | Test (`AccountContractTests`) |
|---|---|
| Password grant with the e-mail returns an access and a refresh token, ~1 h | `Password_grant_with_the_email_returns_an_access_and_a_refresh_token` |
| Refresh grant rotates the refresh token | `Refresh_grant_rotates_the_refresh_token` |
| Wrong password is `400 invalid_grant` | `Wrong_password_is_400_invalid_grant` |
| No token on the API is `403 Unauthenticated` | `No_token_on_the_API_is_403_Unauthenticated` |
| Profile has the sign-in e-mail, `approved` | `Profile_has_a_verified_email` |
| The test account has two cars, exactly one default, and the vehicles list starts with it (live tests need the second car; `FirstRegisteredCar` = the default) | `The_test_account_has_two_cars_one_default_listed_first` |
| Vehicles carry an id and a plate without spaces | `Vehicles_carry_an_id_and_a_plate_without_spaces` |
| The default payment method is a saved card (`flow: saved`, no action needed) | `The_default_payment_method_is_a_saved_card` |
| Sessions and history are lists | `Sessions_and_history_are_lists` |
| Stopping an unknown session is `404 SessionNotFound` | `Stopping_an_unknown_session_is_404_SessionNotFound` |

Free options, read-only (`FreeOptionsContractTests`):

| Behaviour | Test |
|---|---|
| Searching "Biedronka" (shop parkings with free time) returns matching parkings with location codes | `Searching_the_free_time_query_returns_matching_parkings_with_location_codes` |
| A free-time parking's dated quote is 0.00 up to its usual stay (`defaultLengthOfStayInMinutes`) and paid one minute later | `Free_time_is_in_the_quote_exactly_up_to_the_parkings_usual_stay` (on a `FreeTestParkings` parking) |
| Details of a free-time parking carry its tariff table, coordinates and `ctaButtonType: startParking` | `Details_of_a_free_time_parking_carry_its_tariff_and_say_it_can_be_started` |
| A search with a position returns mapped parkings; without one, unmapped ones | `A_search_with_a_position_returns_mapped_parkings_without_one_unmapped` |
| A location-code search (the details' `tariffCode`) returns exactly that parking | `A_location_code_search_returns_exactly_that_parking` (a random saved parking) |
| Map pins carry closed outlines | `Map_pins_carry_closed_outlines` |
| Search `distance` is in kilometres | `Search_distance_is_in_kilometres` (1 km south of a random saved parking) |
| `spaces/{id}?priceOptions=…`: one row per distinct hour asked, in the asked order, each = the dated quote for that stay | `Price_options_rows_come_in_the_asked_order_and_equal_the_quotes` (a saved parking free for the test car, which is the default car: the rows are the default car's prices) |
| The zoomed-out map answers every pin in a Europe-wide box: parkings in every country of `CountriesByZone` (fails if one is missing, warns about a new one), each resolving to a time zone from its coordinates (a few pins have wrong, at-sea coordinates — 3 on 2026-11-28 — and are shown in UTC) | `The_map_shows_parkings_in_every_country_and_each_has_a_time_zone` |
| The history list has no parking id, only its name (the detail `sessionsHistory/{id}` has `spaceId`) — the server maps names to ids; when this fails, switch to the id | `History_list_still_has_no_parking_id` |
| Prices in every country parse with their currency (`PLN`, `EUR`, `SEK`, `NOK`, `DKK`, `GBP`), rows and quotes alike | `Prices_in_every_country_parse_with_their_currency` |
| The display labels still look as expected: "…hour…" for hours 1–2, "…day…" for hour 24 (loose: catches a wording change; nothing is computed from them) | `Price_row_labels_still_read_as_hours_and_a_day` |

One free cycle per run (`SessionContractTests.Free_session_lifecycle`, on a `FreeTestParkings` parking with a dated
0.00 quote for 30 min; fails, with a warning, when none is free):

| Behaviour | Checked |
|---|---|
| A free start with the default saved card runs at once, nothing pending | `startParking` → `{id}`, no `pendingId` / `clientSecret` |
| A started session is listed by `sessions` right away (`active`, vehicle, parking) | ✓ |
| A second start for the same plate is `400 ParkingSessionInvalidArgument` | ✓ |
| A free extension: `updatedPrice` gives the new `endDate`, `updateParkingDuration` moves the same session's end | ✓ |
| Stop is 204, and the session leaves `sessions`; a second stop is 204 too | ✓ |
| Extending a stopped session is `400 ParkingSessionInvalidArgument` | ✓ |
| `sessionsHistory/{id}` has it, not active, 0.00 | ✓ (polled up to ~10 s) |

Free time per car and the price rows (`SessionContractTests.Price_rows_are_the_default_cars_prices_and_free_time_is_per_car`,
one free start on the second car, on a saved parking free for both cars):

| Behaviour | Relied on by |
|---|---|
| After a free session on the second car its quote is paid, while the default car's quote stays 0.00 (free time is per parking **and per car**) | `find_parkings` / `get_parking_details` check another car with quotes |
| The price rows (`priceOptions`, no plate) stay 0.00 then: they are the **default car's** prices, not the last car's | `find_parkings` / `get_parking_details` read the default car's free time off the rows without a quote |

## Trusted, not tested

Behaviours relied on without a live test, because testing them costs money or can't be repeated:

| Behaviour | Observed |
|---|---|
| An expired access token gets the same `403 Unauthenticated` as no token (needs > 1 h, so not in the nightly run) | 2026-11-27, sandbox `expired-token` |
| Hours a tariff doesn't sell get no row, and they're the longest asked (`TariffTable.Read` maps n rows to the first n hours). Not live-tested: probing stays within 24 h | 2026-11-28: Chorzów none beyond 720 h; Biedronka answers 1000 h (so not `maxDuration`) |
| `priceOptions` hour 24 ("Max day price") is the most the current **UTC** day costs (a day cap counts 24 h from the start, not a calendar day), not a dated 24 h stay; shown as "the price for the whole day (UTC day)", never used for durations (a run to 23 h is checked for 24 h with a quote; the row differs from the 24 h quote on day-dependent tariffs) | 2026-11-28, Ostrów: 5.00 at 19:07 Saturday while the 1440-min quote was 0.00; 0.00 at 00:04 Saturday (Friday UTC). **UTC day** confirmed 2026-11-30 00:33 local (Sunday 23:33 UTC): five zones free on Sunday, paid on Monday, all 0.00 (sandbox `parking-pricing` FOUND). 24 h cap: 2026-11-30 09:15, sandbox `day-max`, 30 parkings. Not live-tested: the UTC day shows only in the hour after local midnight, and a capped parking would be a fixed fixture (the saved free parkings have no cap) |
| A paid post-pay start with a saved card runs at once, no interactive step | 2026-11-27, Czarny Dunajec, stopped after 19 s |
| A paid pre-pay start with a saved card is pending, then `completed`; the card is charged at start (PLN 1.00, visa, history `status: paid`, `state: billed`) | 2026-11-27, Markinvest Warszawa al. Wilanowska 363 |
| A paid (pre-pay) extension answers `{status: "awaitingPayment", pendingId}` and is charged; the new end shows in `sessions` within seconds (PLN 0.40 start + 0.40 extension = 0.80 billed) | 2026-11-27, Przy Ratuszu Warszawa, through `start_session` + `extend_session` |
| A pre-pay session stopped early is **not** refunded (stopped after ~30 s, billed the full PLN 1.00) | 2026-11-27, same session |
| (Observed, not relied on: assume no grace) A post-pay session stopped within seconds was billed PLN 0.00 | 2026-11-27: Czarny Dunajec (19 s, quoted PLN 1.00) and Katowice ul. Sobieskiego 23 (17 s, quoted PLN 5.00) |
| `sessionsHistory/{id}` of a **running post-pay** session is `404 SessionNotFound` (end_session treats any failed history read after a stop as "cost not available yet") | 2026-11-27, Czarny Dunajec; 2026-11-29 Wawelska, 404 for all 30 min |
| A post-pay session ends by itself at its planned end and is billed at once (`billed`, end = planned end) | 2026-11-29, Parafia Gdańsk ul. Wawelska 21, 30 min, sandbox `postpay-session` |
| A post-pay quote of 0.00 is billed 0.00 even where the rules text says the stay costs money | 2026-11-29, Wawelska: 30 min billed PLN 0.00 (rules: 15 min free, then 3 PLN per started hour) |
| Right after a post-pay stop, `sessionsHistory/{id}` can lack a parseable `totalPrice` for a moment; it then shows the real stop time and `state: billed` | 2026-11-27, Sobieskiego 23 |
| Biedronka free time is once per 4 h per parking and per car, and shows in the quote | 2026-11-27, Biedronka Żyrardów; per car 2026-11-29 (a second car still free where the first had used it) |
