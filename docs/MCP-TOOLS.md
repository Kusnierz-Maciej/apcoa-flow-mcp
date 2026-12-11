# MCP tools

The human-facing reference for the server's tools: names, inputs, example outputs. Update it in the same change
whenever a tool is added, renamed, or changes its parameters, behaviour or output. Tool names follow the APCOA Flow
API's naming, except that a parking (the API's "space") is always called a parking: a parking is the place, a
session is parking there.

This is the 2.0.0 tool set, for the current APCOA Flow app and its API (parkings in Poland, Sweden, Norway, Denmark,
Italy, Austria, Germany, Ireland and the UK). Amounts are in the parking's currency as APCOA quotes them; times are the
parking's local time (UTC, labelled, when the place isn't known).

## Overview

A **parking** is the place; a **session** is parking there.

| Tool | Description |
|---|---|
| `get_vehicles` | The vehicles (license plates) on the account, with the default flagged and the user's description. |
| `find_parkings` | Parkings by name or text (brand like "Biedronka", town like "Tromsø", street, postcode, location code) and/or near a position, through APCOA's own search; near a position nearest first, measured to the parking's outline when it has one. The first 5 results get a short summary: free time, then the prices as the APCOA Flow app shows them (`Up to 1 hour NOK 7.00 · Up to 2 hours NOK 14.00 · Max day price NOK 252.00`). A shop's free time is per car, so it's shown for one car: the account's only car, else the plate you give (without one, an account with several cars gets only the prices and a note asking for a plate). |
| `get_parking_details` | Everything about one parking: location (address, coordinates, outline), status, how sessions work there (app or plate recognition), usual and longest stay, pricing (the prices as the app shows them and the operator's rules; the free time and what a stay starting now costs hour by hour, for the account's only car or the plate you give), amenities (EV charging, season tickets, pre-booking). |
| `get_price` | The price of a stay starting now for one of your vehicles (free time included), and how long it can be free. Give a length or an end time (`until`: "18:00"); the start and extend tools take `until` too. |
| `get_active_sessions` | Running sessions with time left, in the parking's local time. |
| `get_session_history` | Recent sessions with cost, in the parking's local time. |
| `start_session` | Start a session. **May cost money**: free starts at once; paid returns the price first (a stay always runs to the longest one at the same price, and says so) and starts on a second call with the exact `confirmedCost` (in the parking's currency: PLN, EUR, SEK, NOK, DKK, GBP). No cost limit: the user confirms every paid stay. Paid only with the account's default saved card. |
| `start_free_session` | Start only if free for the vehicle right now (any free time included); never charges. Defaults to the whole free time. |
| `start_session_here` / `start_free_session_here` | The same at the parking you're at (nearest by outline or pin); lists the candidates when GPS can't tell two apart. |
| `extend_session` | Make a running session longer (to the longest end at the same price, e.g. up to a day cap); same price confirmation. |
| `end_session` | End a running session and report the final cost. |

Tools that take a parking or session id also take the parking's name (`parkingName`; optional on `get_price` and
`get_parking_details`). It isn't sent to APCOA — it makes the client's permission prompt show *which* parking. Paid
sessions are only ever charged to the account's **default** payment method, and only when that's a saved card (a
known limitation: no 3-D Secure, Apple Pay or payment pages).

Amounts are in the parking's currency as APCOA quotes them (PLN, EUR, SEK, NOK, DKK, GBP — parkings in Poland,
Sweden, Norway, Denmark, Italy, Austria, Germany, Ireland and the UK), durations in minutes, distances in metres. Times are the
parking's local time (from its position, so right wherever you are); a time whose place isn't known is in UTC and
says so. Prompts and known limitations are at the [end](#prompts).

All tool errors come back as `"isError": true` with a plain message, e.g.:

- `APCOA rejected the account's sign-in (the password may have changed). Reconnect this APCOA connector in the AI
  client's settings (disconnect and connect it again), or update the credentials it uses, then retry.`
- `APCOA is temporarily unavailable (HTTP 503). Try again in a moment.`
- `APCOA didn't answer in time. Try again in a moment.` (after about 10 s, retries included)
- `APCOA's sign-in is taking longer than usual (it can take over a minute after a long pause). It's still running in the
  background: wait about a minute, then try again.`

## `get_vehicles`

The vehicles (license plates) on the account. Read-only, idempotent. No inputs.

Output: one line per vehicle, `plate [default] - description` (the description is the user's own label from the
APCOA Flow app, left out when empty):

```
ABC12345 [default] - Test Car
```

With no vehicles: `No vehicles on the account.`

## `find_parkings`

Find parkings by name or text and/or near a position. Read-only, idempotent.

| Input | |
|---|---|
| `query` | Name or text: shop brand ("Biedronka" — shop parkings that come with free time), town ("Tromsø"), street, postcode or the parking's location code. Optional when a position is given. |
| `latitude`, `longitude` | Position to search around. |
| `radiusMeters` | Without a query: the radius around the position (default 2000). |
| `licensePlate` | One of the account's vehicles: the free time in the first 5 summaries is for this car (a shop's free time is per car). Optional when the account has one car; with several and no plate, the results show only the prices, with a note asking for a plate (users can't choose a "default" car in the app, so none is picked for them). For the car whose prices the parking lists (the API's default car) the free time is read off the prices, no quote: `free up to … for ABC12345`. For another car it's checked with one quote per summary (`free now for up to … for XYZ123`, `free now for at least …`, `free now for XYZ123 (get_price says for how long)` or `paid now for XYZ123`). A plate that isn't on the account: a note, no free time. |

- **With a query** (with or without a position): APCOA's own search, which also matches addresses, towns and location
  codes. With a position the nearest come first (any distance); without one the distance is left out. Hits near the
  position are measured to the parking's **outline** when it has one ("you are inside it", "… (to its edge)").
- **Position only**: every parking on the map within the radius, nearest first, by outline or pin.
- Results are always parkings on the map: a position-less API search returns unmapped duplicates (no coordinates, no
  address), so a name-only query is searched around a fixed anchor (the middle of Poland). It only orders the
  results: "Tromsø", "Aalborg" or "Newcastle" find the same parkings from there as from a local position (2026-11-28).
- **The first 5 results get a short summary** from the parking's hourly prices (one details call each): the free time
  for one car (the account's only car, or `licensePlate`), then the price rows exactly as the APCOA Flow app shows
  them (they are one car's prices — the API's default car's — so a shop's free time it has used shows as paid;
  "Up to 1 hour", "Up to 2 hours", "Max day price" — the server writes these labels; "Max day price" is the price
  for the whole day (UTC day: just after local midnight it's still yesterday's) — usually what 24 h from now costs (a
  day cap counts 24 h from the start), but not where prices depend on the day (daytime-only street zones, night rates,
  weekend charging): use `get_price` for an exact stay).

Near a position (summaries left out here):

```
[3f6f0269-d77a-4ff6-bc88-8ac41c7b7e3f] SPP Czarny Dunajec - you are inside it - Czarny Dunajec, 34-470 Poland (code 26397)
[7138743d-7fe6-4c6a-a328-6280601d04f6] SPP Czarny Dunajec Abonamentowy - 23 m (to its edge) - Czarny Dunajec, 34-470 Poland
[7acd8ec5-4e5e-4662-ae8b-a8be2a60d6ba] SPP Czarny Dunajec - parking w pasie ruchu drogowe - 84 m - Czarny Dunajec, 34-470 Poland (code 29086)
```

By name, in another country:

```
[14bd368f-ab4b-4f5d-8e4c-623657ba6d53] UNN Åsgård - Tromsø, TROMSØ, 9016 Norway (code 9213) - Up to 1 hour NOK 7.00 · Up to 2 hours NOK 14.00 · Max day price NOK 252.00
```

```
[c78e0ce2-64af-4592-b01b-4372e341f687] Biedronka Jelenia Góra ul. Sobieskiego 58 - ul. Sobieskiego 58, Jelenia Góra, 58-500 Poland (code 25898) - free up to 1 h 30 min for ABC12345 · Up to 1 hour PLN 0.00 · Up to 2 hours PLN 2.00 · Max day price PLN 90.00
[1303023a-d5d8-4174-b0e3-c8e406e33a9b] Chorzów ul. Moniuszki 4 - 18.96 km - ul. Moniuszki 4, Chorzów, 41-500 Poland (code 22919) - Up to 1 hour PLN 3.00 · Up to 2 hours PLN 7.00 · Max day price PLN 30.00
```

## `get_parking_details`

Everything about one parking. Read-only, idempotent. Inputs: `parkingId`, `licensePlate?` (optional when the
account has one car), `parkingName?` (shown in the permission prompt only).

- **Location**: address, coordinates, whether it has an outline on the map (distances are then measured to its edge).
- **Sessions**: status ("Open", "AutoPay"), whether you start sessions (in this server or the app) or the parking
  recognises plates and starts and ends them by itself, the usual stay (shop parkings: their free window) and the
  longest stay.
- **Pricing**: the price rows exactly as the APCOA Flow app shows them (labels written by the server), and the rules
  as the operator writes them. For the car (the account's only car, or `licensePlate`): when the parking's prices are
  that car's (the API's default car), what a stay starting now costs hour by hour for the next day, labelled with its
  plate; for another car, its free time right now (one or two quotes: "For XYZ123 right now: free for up to 1 h 30
  min" or "no free time; 1 h costs …"). Several cars and no plate: a note asking for one. The hour-by-hour prices are
  exact for a stay of up to 23 h starting now; for a longer stay, a later start or another car, use `get_price`.
- **Amenities**: EV charging, season tickets, pre-booking, flexi permits, municipal parking; payment providers
  (Stripe; in Norway also Vipps and Nets).

```
[3f6f0269-d77a-4ff6-bc88-8ac41c7b7e3f] SPP Czarny Dunajec (location code 26397)
Location:
  Address: Czarny Dunajec, 34-470 Poland
  Coordinates: 49.44096, 19.855513
  Outline on the map: yes (10 points; distances are measured to its edge)
Sessions:
  Status: Open
  You start and end a session (start_session / start_free_session, or in the APCOA Flow app).
Pricing:
  Up to 1 hour: PLN 0.00
  Up to 2 hours: PLN 1.00
  Max day price: PLN 22.00
  Hour by hour if you start now (for ABC12345): up to 1 h: 0.00 PLN, 2 h: 1.00 PLN, 3 h–23 h: 2.00 PLN
  Rules: Parking dostępny 24h. Płatny: Poniedziałek - Piątek 8:00 - 16:00. Sobota 8:00 - 13:00. 1 PLN za pierwszą rozpoczętą godzinę. …
  Parking fees: Prices include convenience fees
Amenities: season tickets
Payment: card (Stripe)
```

A plate-recognition parking (e.g. Lidl Poznań ul. Fabryczna 23) says `Sessions can't be started here …` and
`Plate recognition: sessions start and end automatically when the car enters and leaves.`; the start tools refuse
there. Any other parking the tools can't start (a pay-on-exit car park, a charger) says `Sessions can't be
started here with these tools.` and the start tools refuse there (pay on exit: [PAY-ON-EXIT-FINDINGS.md](PAY-ON-EXIT-FINDINGS.md)).

## `get_price`

The price of a stay starting now, for one of the account's vehicles, as APCOA quotes it: free time the parking gives
(e.g. a shop's free 1.5 h once per 4 h) is already included. When the stay can be free, also how long. Read-only,
idempotent. Inputs: `parkingId`, `licensePlate` (spaces and case don't matter), either `durationMinutes` or
`until` (see below), and `parkingName?` (shown in the permission prompt only).

```
Biedronka Opole ul. Ozimska 48, ABC12345, 2 h from now: 2.00 PLN (charged at start).
Free for up to 1 h 30 min for this vehicle right now; longer stays cost money.
```

```
UNN Åsgård, ABC12345, 1 h 38 min from now (until 23:30): 14.00 NOK (charged at the end).
```

"Charged at start" (pre-pay) or "charged at the end" (post-pay) says when the default card is charged.

## `get_active_sessions`

The running sessions: session id (for `extend_session` / `end_session`), parking, plate, start and end (the parking's local
time; "UTC" when its place isn't known; the date is shown when it isn't today), time left, how it's paid, and whether it can't be extended or stopped early.
Read-only, idempotent.

```
[35da0b7f-4860-4c98-b22e-2121ac0f1b2a] Targowiska Miejskie Ostrów Wlkp. III - ABC12345, from 14:50 until 15:20 (20 min left), paid at start
```

A session with no end time (plate recognition, or a pay-on-exit parking started in the app) says so instead of the
end, and so does a start whose session comes back without one (`Started: … Note: it has no end time …`):

```
[35da0b7f] Katowice ul. Sobieskiego 23 - ABC12345, from 14:50 (it has no end time and runs until it's ended: remember to end it (end_session) when you leave), charged at the end, can't be extended
```

With none: `No parking session is running.`

## `get_session_history`

The 10 most recent sessions, newest first: parking, plate, when it ended (the parking's local time), cost (the state
is added when it isn't `billed`). Read-only, idempotent.

History entries name the parking but carry no id (2026-11-28; a live test fails once they do). The parking's id comes
from a **name → id** memory filled whenever the server sees a parking (details, search results, map pins, running
sessions); for a name not seen yet, from that entry's detail (`sessionsHistory/{id}` has `spaceId`) — once per
parking. The zone then comes from the id. If that fails, the time is shown in UTC, labelled.

```
Biedronka Żyrardów ul. Legionów Polskich 61 - ABC12345, ended 2026-11-26 15:04, 0.00 PLN
```

With none: `No past parking sessions on the account.`

For **pre-pay** sessions APCOA keeps the *planned* end in its history even after an early stop, so "ended" can be
later than the real stop; post-pay sessions show the real stop time.

## Starting, extending and ending sessions

All of these change something and are never idempotent (each start can cost money), except `end_session`.
`end_session` is marked destructive, so clients always ask before it. Tools that
act on a parking or session id also take **`parkingName`**: it isn't sent to APCOA, it only makes the client's
permission prompt say *which* parking.

**Payment**: always the account's **default** payment method. A **paid** start or extension needs it to be a saved
card charged without any extra step (`flow: saved`, no action needed — not Apple Pay, not the hosted checkout page);
otherwise the tool refuses before starting and says to set a saved card as the default in the APCOA Flow app. Free
starts and extensions work with any default method (its id is sent, as the app does; nothing is charged).

**Free** means the dated quote for this vehicle is 0.00 — whatever the reason (a free tariff, a shop's free time, a
one-time free period). The **free window** and the **longest stay at the same price** are read off the parking's
own price curve (its details asked with `priceOptions` 1–24: one row per hour, in that order, each the price of a stay
of up to N hours starting now; hour 24 is the day maximum and isn't used for durations) and verified with one quote for
the vehicle — never searched for. A run that reaches the curve's end (23 h) is checked for a full day first (a day cap
counts 24 h from the start), then 23 h: a second quote only when 24 h costs more. Row labels are display text and are
never read. A concrete stay (any length, also across days) is always priced by a quote, as in the APCOA Flow app. The
curve has whole hours, so within the last free hour the parking's preselected duration decides (shop parkings: their
free window, e.g. Biedronka's 90 min → "free for up to 1 h 30 min"); without one it says "free for at least N h". If
the curve shows no free time for the vehicle, the stay is only known to be free right now; a free start without a
duration then uses the parking's usual duration (or 60 min) and still starts only if that quote is 0.00.

| Tool | Inputs | Does |
|---|---|---|
| `start_session` | `parkingId`, `parkingName`, `licensePlate`, `durationMinutes?` or `until?`, `confirmedCost?` | Free → starts at once. Paid → the first call returns the price and starts nothing; call again with the same `durationMinutes` (or `until`) and the exact `confirmedCost` (the quoted amount, in the parking's currency) after the user agrees. **No cost limit**: the user confirms every paid stay. **Same price, longer stay:** when a longer stay costs the same (read off the parking's hourly prices, checked with one quote — e.g. PLN 0.40 per started hour: 15 min → the full hour), the session runs that long; the quote says so ("so the session will run until about …") and the result reports it. Without a duration: the whole free window when free, else the parking's usual duration (60 min if it has none). |
| `start_free_session` | `parkingId`, `parkingName`, `licensePlate`, `durationMinutes?` or `until?` | Only if free for the whole stay; never charges. Without a duration: the whole free window. |
| `start_session_here` / `start_free_session_here` | `latitude`, `longitude`, `licensePlate`, `durationMinutes?` or `until?`, (`confirmedCost?`), `radiusMeters?` | The same at the nearest parking within the radius (default `ApcoaFlow__CurrentLocationRadiusMeters`, 300 m), measured to its outline when it has one. If the position is inside exactly one outline, that one. If two parkings are within **30 m** of each other in distance (GPS can't tell them apart), nothing starts and both are listed. |
| `extend_session` | `sessionId`, `parkingName`, `minutes` or `until` (the new end), `confirmedCost?` | Quotes the extension (stretched to the longest end at the same price: from the hourly prices, else the next full hour); free → extends at once, paid → price first, then with `confirmedCost` (the same call the APCOA app makes: `updatedPrice`). A paid extension answers "awaiting payment" with a pending id, which is followed like a paid start's (a failed payment is reported). Reports "Extended" only once the end has moved past the old one and reached the new one (it waits up to ~20 s; an extension APCOA processes later is reported as accepted, not to be repeated). |
| `end_session` | `sessionId`, `parkingName` | Stops the session, then reads the final cost from the history. |

**`until`** — an end time instead of a length, the way people say it ("park until 18:00"): a clock time in the
**parking's** local time (from its coordinates; UTC when its place isn't known — what matters is the time where the
car is, wherever the user is), meaning its next occurrence ("8:00" late in the evening is tomorrow morning), or a date and time
("2026-12-05 18:00"). It becomes the minutes from now (rounded up), or for `extend_session` from the session's current
end. Give minutes or `until`, not both. A paid quote then says to call again with the same `until`.

**Times** are the parking's local time. The API gives times in UTC and no zone; a parking's zone comes from its
coordinates through an offline time-zone map (GeoTimeZone; a live test checks every parking on the map resolves) and
is kept in memory whenever the server sees that parking (any details call, search result or map pin). A parking
whose coordinates are at sea (a few have wrong ones) is shown in UTC. A running session whose parking wasn't
seen yet costs one details call. Times whose place isn't known are in **UTC and labelled** ("14:04 UTC"): a parking
without a position, or a history entry whose parking can't be found. (The APCOA web app shows times in the browser's own zone.)

**Same price, longer stay** (every mode — minutes, `until`, free and paid starts, extensions): a free stay runs to the
end of the free window; a paid start to the longest stay at the same price from the parking's hourly prices; an
extension to the longest end at the same price, from the same hourly prices read as the session's whole length since
its start (e.g. Chorzów, 30 PLN from 8 h: an extension at 8 h runs to 24 h at no extra cost — the cap counts 24 h from
the start; the hourly prices end at 23 h, so the full day is checked with a quote first, then 23 h), else the next full
hour of the session. Each is checked with a quote first, announced in the quote ("…so the session will run until about
16:00") and reported in the result ("It runs until 16:00: 1 h cost the same as the 15 min asked for.").

Refusals are normal results (not errors): a parking where sessions can't be started (plate recognition), unknown plate, a running session for that plate (it's named, with its
id), not free, over the free window, price changed since the quote, default payment method not
a saved card, longer than the parking allows, no parking nearby, too close to call. If a paid start ever comes back
needing an interactive payment step (3-D Secure), the session is ended at once and the tool says so. If APCOA accepted
a start or an extension but the server couldn't read the result back, the tool says so and that it must **not** be
repeated (check `get_active_sessions`): a retry could charge twice. The same when a start or an extension got no
answer at all: the server looks at the running sessions first, reports it as done if it shows there, and otherwise says
it isn't confirmed. An unconfirmed `end_session` is checked the same way; that one is safe to call again.

```
Started: [046ca4c0-fc81-4506-bb9f-d387b48e3ca8] Targowiska Miejskie Ostrów Wlkp. III - ABC12345, from 21:49 until 22:04 (free).
```

```
1 h at Czarny Dunajec for ABC12345 costs 1.00 PLN, charged at the end to visa ****1234. Nothing was started yet:
confirm with the user, then call again with durationMinutes=60 and confirmedCost=1.00 (PLN).
```

```
ABC12345 already has a running session: [046ca4c0-…] Targowiska Miejskie Ostrów Wlkp. III - ABC12345, from 21:49 until 22:04. End it with end_session (or extend it with extend_session) before starting another one.
```

```
Extended: [046ca4c0-fc81-4506-bb9f-d387b48e3ca8] Targowiska Miejskie Ostrów Wlkp. III - ABC12345, from 21:49 until 22:19 (free).
Ended the session at Targowiska Miejskie Ostrów Wlkp. III (ABC12345). Final cost: 0.00 PLN.
```

## Prompts

Shortcuts you pick yourself (slash commands in Claude Code, the "+" menu in claude.ai); they never run on their own.
The `plate` argument autocompletes from your vehicles and `parking` from the parkings of your recent sessions:

| Prompt | Does |
|---|---|
| `park_free_here` | Free session at the parking you're at (confirms first; never starts a paid one) |
| `park_free_at` | Free session at a parking you name, e.g. one you used before (confirms first; never paid) |
| `end_parking` | End the running session after confirming, and report the cost |
| `parking_costs` | What parking cost this month (or another period), from the session history |

They are defaults: if you have your own instructions or skills for APCOA parking, those should win (the prompt text
asks the model to prefer them — a hint, not enforced). Turn prompts off with `Prompts__Enabled=false`.

## Known limitations

- **Payment**: paid sessions use only the account's **default** payment method, and only when it's a saved card
  charged without any extra step. No 3-D Secure, Apple Pay or hosted payment page; set a saved card as the default in
  the APCOA Flow app.
- **Sign-in** with e-mail + password needs the e-mail to be verified in the APCOA Flow app.
- **APCOA's sign-in is slow**: 7–8 s, and sometimes over a minute after a long pause. A tool call waits 20 s for it, then
  asks to try again in a minute; the sign-in goes on in the background.
- **Pre-pay** parkings charge at start and don't refund an early stop.
- **Plate-recognition** parkings start and end sessions by themselves; the start tools refuse there.
- **Pay-on-exit** parkings (barrier car parks: the session has no end time and you pay for the stay when you leave)
  aren't supported: the start tools refuse them (see [PAY-ON-EXIT-FINDINGS.md](PAY-ON-EXIT-FINDINGS.md)). A running
  session with no end time is listed with a reminder to end it.
- **Same price, longer stay** looks at most a day ahead: the parking's hourly prices end at 23 h, and a run that
  reaches them is checked for a full 24 h with a quote (a day cap counts 24 h from the start); longer stays are still
  quoted exactly.
- Not supported: promo codes, booking ahead, favourites, adding vehicles or payment methods, EV charging,
  permits/passes/season tickets, receipts or invoices.
